using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>
/// Imports PM tasks (checklists), time and meter schedules, multiple-PM rules, meters, readings and links PM work orders.
/// The "PM" stage: it saves in batches (0.29.7) and lets go of everything at its end.
/// <para>
/// A mirror sync (0.45.0) follows 4CSQL. Schedules take 4CSQL's timing, dates and counters, as an import does, and the Remove stage removes
/// those 4CSQL deleted: a round split by site is seen part by part, and every part of a round this run could not rebuild (its task or assets
/// not found, or the round column not read) is seen as it is. A task's steps are matched with 4CSQL's by sequence (R19): a matched step takes
/// 4CSQL's text and keeps what only CMX holds, one 4CSQL no longer has is marked doomed, and a new one waits for the Remove stage (R15).
/// A reading follows 4CSQL's meter, value and date.
/// </para>
/// </summary>
static class PmImport
{
    /// <summary>The most keys one query of a mirror sync lists (SQL Server takes at most 2,100 parameters).</summary>
    private const int MirrorPage = 1000;

    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, LegacyWork w, LegacyReport report, ImportBatcher b, MirrorBook book,
        Func<string?, Site> siteFor, IReadOnlyDictionary<string, Location> locByCode, IReadOnlyDictionary<string, Asset> assetByNumber,
        Func<string?, string?, Location?> section)
    {
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;
        static string K(string? s) => (s ?? "").Trim();
        static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
        static DateOnly? Day(DateTime? d) => d is { Year: > 1900 } v ? DateOnly.FromDateTime(v) : null;
        static decimal? Dec(double? v) => v is null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) ? null : Math.Round((decimal)v.Value, 3);
        static bool Active(int? v) => v is null || v != 0;
        static (string Title, string? Remainder) Split(string? text, string fallback)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0) return (fallback, null);
            var first = t.Split('\n')[0].Trim();
            return (first.Length > 300 ? first[..297] + "…" : first, t == first ? null : Trunc(t, 8000));
        }
        var trades = await db.Trades.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef != null).ToDictionaryAsync(t => t.LegacyRef!, t => t.Id, ci, ct);
        Guid? Trade(string? id) => int.TryParse(id, out var i) && trades.TryGetValue($"trade:{i}", out var g) ? g : null;
        WorkPriority Priority(int? id)
        {
            var n = (id is { } i ? w.Priorities.GetValueOrDefault(i) : null)?.ToLowerInvariant() ?? "";
            return n.Contains("emergen") ? WorkPriority.Urgent : n.Contains("urgent") || n.Contains("safety") ? WorkPriority.High : n.Contains("routine") ? WorkPriority.Low : WorkPriority.Medium;
        }
        static (int Frequency, FrequencyUnit Unit) Interval(int? freqUnits, int? frequency)
        {
            var f = Math.Max(1, frequency ?? 1);
            return (freqUnits ?? 1) switch
            {
                7 => (f, FrequencyUnit.Week),
                365 => (f, FrequencyUnit.Year),
                var u => (Math.Clamp(u * f, 1, 1000), FrequencyUnit.Day), // 4CSQL months are 28 days: keep the exact legacy cadence
            };
        }

        // ---------- PM tasks ----------
        var tasks = await db.PmTasks.IgnoreQueryFilters().Include(t => t.Steps).Where(t => t.TenantId == tenantId && !t.IsDeleted).ToListAsync(ct);
        var taskByCode = new Dictionary<string, PmTask>(ci);
        foreach (var t in tasks) taskByCode.TryAdd(t.Code, t);
        var steps = w.ChecklistSteps.GroupBy(s => K(s.ChecklistNo), ci).ToDictionary(g => g.Key, g => g.OrderBy(s => s.SeqNo).ThenBy(s => s.ElementId).ToList(), ci);
        foreach (var st in w.ChecklistSteps) book.Seen("PM step", $"pmstep:{st.ElementId}"); // before any rule below leaves one out
        // A mirror sync's steps of a task by 4CSQL's sequence (R19): its SeqNo when each step has its own (as 4CSQL numbers them), else its
        // place in 4CSQL's order, as an import numbers them.
        List<(int Seq, string Text)> StepSet(string code)
        {
            var list = (steps.GetValueOrDefault(code) ?? []).Where(s => !string.IsNullOrWhiteSpace(s.TaskDesc)).ToList();
            var bySeqNo = list.All(s => s.SeqNo is > 0 and <= int.MaxValue) && list.Select(s => s.SeqNo).Distinct().Count() == list.Count;
            return list.Select((s, i) => (bySeqNo ? (int)s.SeqNo!.Value : i + 1, Trunc(s.TaskDesc!.Trim(), 2000)!)).ToList();
        }
        var stepSets = new Dictionary<Guid, (PmTask Task, List<(int Seq, string Text)> Want)>(); // a mirror sync: the tasks 4CSQL lists, with its steps
        foreach (var c in w.Checklists.Where(c => !string.IsNullOrWhiteSpace(c.ChecklistNo)))
        {
            var code = Trunc(K(c.ChecklistNo), 50)!;
            book.Seen("PM task", $"pmtask:{code}");
            var isNew = !taskByCode.TryGetValue(code, out var task);
            // A new task's steps are saved with it (a re-run adds steps only to a new task). A mirror sync compares every task's steps below.
            var rows = 1 + (!book.Mirror && isNew && steps.TryGetValue(code, out var stepList) ? stepList.Count(s => !string.IsNullOrWhiteSpace(s.TaskDesc)) : 0);
            await b.StartGroupAsync(rows, "A new PM task and its steps");
            if (isNew) { task = new PmTask { Code = code, Name = "" }; db.PmTasks.Add(task); taskByCode[code] = task; report.Created("PM task"); }
            else report.Updated("PM task");
            var (name, rest) = Split(c.CheckListName, code);
            task!.Name = name; task.Description = rest ?? (string.IsNullOrWhiteSpace(c.Tasks) ? null : Trunc(c.Tasks.Trim(), 8000));
            task.EstimatedHours = c.EstimatedLaborHours is > 0 and < 100000 ? Math.Round((decimal)c.EstimatedLaborHours.Value, 2) : null;
            task.IsActive = Active(c.Active); task.LegacyRef = $"pmtask:{code}";
            if (book.Mirror) stepSets.TryAdd(task.Id, (task, StepSet(code)));
            else if (isNew && steps.TryGetValue(code, out var list))
            {
                var seq = 0;
                foreach (var st in list.Where(s => !string.IsNullOrWhiteSpace(s.TaskDesc)))
                {
                    var step = new PmTaskStep { PmTaskId = task.Id, Sequence = ++seq, Description = Trunc(st.TaskDesc!.Trim(), 2000)! };
                    task.Steps.Add(step); db.PmTaskSteps.Add(step); report.Created("PM step"); // added explicitly, as its key is set when it is made
                }
            }
            await b.KeepAsync(rows);
            await b.EndGroupAsync();
        }
        await b.FlushAsync();
        foreach (var (task, want) in stepSets.Values) await MirrorStepsAsync(task, want);
        await b.FlushAsync();
        // A mirror sync (R19): a task's steps are matched with 4CSQL's by sequence. A matched step takes 4CSQL's text in place and keeps all
        // that only CMX holds (Arabic text, type, unit, decimals, measurement point, photo, safety, follow-up); a step whose sequence 4CSQL no
        // longer has (or a second step with one sequence) is marked doomed; a sequence new in 4CSQL waits for the Remove stage (R15).
        async Task MirrorStepsAsync(PmTask task, List<(int Seq, string Text)> want)
        {
            var have = task.Steps.OrderBy(s => s.Sequence).ThenBy(s => s.Id).ToList();
            book.Managed("PM step", have.Count);
            var texts = want.ToDictionary(x => x.Seq, x => x.Text);
            var matched = new HashSet<int>();
            foreach (var step in have)
            {
                if (!texts.TryGetValue(step.Sequence, out var text) || !matched.Add(step.Sequence)) { book.Doomed("PM step", step); continue; }
                if (step.Description == text) continue;
                b.Track(step);
                step.Description = text;
                report.Updated("PM step");
                await b.KeepAsync();
            }
            var missing = want.Where(x => !matched.Contains(x.Seq)).ToList();
            if (missing.Count == 0) return;
            var taskId = task.Id;
            book.Pending("PM step", missing.Count, async () =>
            {
                await b.StartGroupAsync(missing.Count, "A PM task's steps");
                foreach (var (seq, text) in missing)
                {
                    var step = new PmTaskStep { PmTaskId = taskId, Sequence = seq, Description = text };
                    db.PmTaskSteps.Add(step);
                    report.Created("PM step");
                    await b.ReleaseAsync(step);
                }
                await b.EndGroupAsync();
            });
        }

        // ---------- Meters (legacy pmmeters combine the meter and its PM) ----------
        var meters = await db.Meters.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && !m.IsDeleted).ToListAsync(ct);
        var meterByCode = new Dictionary<string, Meter>(ci);
        foreach (var m in meters) meterByCode.TryAdd(m.Code, m);
        var lastReading = w.Readings.Where(r => r.Reading is not null).GroupBy(r => K(r.MeterNo), ci).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date).Last(), ci);
        foreach (var lm in w.Meters.Where(m => !string.IsNullOrWhiteSpace(m.MeterNo)))
        {
            book.Seen("Meter", $"meter:{Trunc(K(lm.MeterNo), 50)}");
            if (string.IsNullOrWhiteSpace(lm.AssetNo) || !assetByNumber.TryGetValue(K(lm.AssetNo), out var asset)) { report.Warn($"Meter {lm.MeterNo}: asset '{lm.AssetNo}' not found, skipped."); continue; }
            var code = Trunc(K(lm.MeterNo), 50)!;
            if (!meterByCode.TryGetValue(code, out var meter)) { meter = new Meter { Code = code, Name = "", Unit = "" }; db.Meters.Add(meter); meterByCode[code] = meter; report.Created("Meter"); }
            else report.Updated("Meter");
            meter.Name = Split(lm.MeterDescription, code).Title is var n && n.Length > 200 ? n[..200] : Split(lm.MeterDescription, code).Title;
            meter.AssetId = asset.Id; meter.Unit = Trunc(string.IsNullOrWhiteSpace(lm.Units) ? "units" : lm.Units.Trim(), 30)!;
            meter.MaxDailyIncrement = lm.max_daily_reading is > 0 ? lm.max_daily_reading : null; meter.LegacyRef = $"meter:{code}";
            if (lastReading.TryGetValue(code, out var lr)) { meter.CurrentReading = Dec(lr.Reading); meter.LastReadAt = lr.Date is { } dt ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)) : null; }
            else if (meter.CurrentReading is null) meter.CurrentReading = Dec(lm.LastPMreading);
            await b.KeepAsync();
        }
        await b.FlushAsync();
        static DateTimeOffset? ReadAt(DateTime? d) => d is { } v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)) : null;
        if (!book.Mirror)
        {
            var existingReadings = (await db.MeterReadings.IgnoreQueryFilters().Where(r => r.TenantId == tenantId && r.LegacyRef != null).Select(r => r.LegacyRef!).ToListAsync(ct)).ToHashSet(ci);
            foreach (var r in w.Readings)
            {
                book.Seen("Meter reading", $"reading:{r.ReadingID}");
                if (r.Reading is null || !meterByCode.TryGetValue(K(r.MeterNo), out var meter) || !existingReadings.Add($"reading:{r.ReadingID}")) continue;
                var reading = new MeterReading { TenantId = tenantId, MeterId = meter.Id, Value = Dec(r.Reading) ?? 0, Source = ReadingSource.Import, LegacyRef = $"reading:{r.ReadingID}",
                    ReadAt = ReadAt(r.Date) ?? DateTimeOffset.UtcNow };
                db.MeterReadings.Add(reading);
                report.Created("Meter reading");
                await b.ReleaseAsync(reading);
            }
        }
        else
        {
            // A mirror sync: a reading CMX has follows 4CSQL's meter, value and date (a date 4CSQL doesn't give keeps CMX's); a new one is added.
            // Compared a page of keys per query, read untracked, and tracked again only when it changes.
            foreach (var r in w.Readings) book.Seen("Meter reading", $"reading:{r.ReadingID}");
            foreach (var page in w.Readings.Where(r => r.Reading is not null && meterByCode.ContainsKey(K(r.MeterNo))).DistinctBy(r => r.ReadingID).Chunk(MirrorPage))
            {
                var keys = page.Select(r => $"reading:{r.ReadingID}").ToArray();
                var have = (await db.MeterReadings.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId && keys.Contains(x.LegacyRef!)).ToListAsync(ct))
                    .GroupBy(x => x.LegacyRef!, ci).ToDictionary(g => g.Key, g => g.First(), ci);
                foreach (var r in page)
                {
                    var key = $"reading:{r.ReadingID}";
                    var (meterId, value, at) = (meterByCode[K(r.MeterNo)].Id, Dec(r.Reading) ?? 0, ReadAt(r.Date));
                    if (!have.TryGetValue(key, out var reading))
                    {
                        reading = new MeterReading { TenantId = tenantId, MeterId = meterId, Value = value, Source = ReadingSource.Import, LegacyRef = key, ReadAt = at ?? DateTimeOffset.UtcNow };
                        db.MeterReadings.Add(reading);
                        report.Created("Meter reading");
                    }
                    else if (reading.MeterId != meterId || reading.Value != value || (at is { } t && reading.ReadAt != t))
                    {
                        b.Track(reading);
                        (reading.MeterId, reading.Value, reading.ReadAt) = (meterId, value, at ?? reading.ReadAt);
                        report.Updated("Meter reading");
                    }
                    else continue;
                    await b.ReleaseAsync(reading);
                }
            }
        }
        await b.FlushAsync();

        // ---------- PM schedules ----------
        var schedules = await db.PmSchedules.IgnoreQueryFilters().Include(s => s.ExtraTasks).Include(s => s.Assets).Where(s => s.TenantId == tenantId && !s.IsDeleted).ToListAsync(ct);
        var schedByCode = new Dictionary<string, PmSchedule>(ci);
        foreach (var s in schedules) schedByCode.TryAdd(s.Code, s);
        var siteCodeById = await db.Sites.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var roundsByPmNo = new Dictionary<string, List<PmSchedule>>(ci); // a round spanning sites is split into one schedule per site
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        (Site site, Guid? loc, Guid? asset)? Place(string? siteCode, string? assetNo, string? locNo, string? sectionNo = null)
        {
            var asset = !string.IsNullOrWhiteSpace(assetNo) && assetByNumber.TryGetValue(K(assetNo), out var a) ? a : null;
            var loc = (!string.IsNullOrWhiteSpace(locNo) && locByCode.TryGetValue(K(locNo), out var l) ? l : null) ?? section(siteCode, sectionNo);
            if (asset is null && loc is null) return null;
            var site = asset is not null ? siteFor(null) : siteFor(siteCode);
            Guid siteId = asset?.SiteId ?? loc!.SiteId;
            return (site.Id == siteId ? site : new Site { Id = siteId, Code = "", Name = "" }, loc?.SiteId == siteId ? loc.Id : asset?.LocationId, asset?.Id);
        }
        // The most rows one schedule's save can hold: the schedule, its extra-task rules and its round's assets, before and after. They are
        // made together (Apply), so they are saved together.
        int Rows(string code, LPmSchedule p, int assets)
        {
            var s = schedByCode.GetValueOrDefault(code);
            return 1 + assets + (s?.Assets.Count ?? 0) + (s?.ExtraTasks.Count ?? 0) + w.MultiplePm.Count(m => ci.Equals(K(m.MPMNo), K(p.PMNo)));
        }
        PmSchedule Upsert(string code, string legacyRef)
        {
            if (!schedByCode.TryGetValue(code, out var s)) { s = new PmSchedule { Code = code, Name = "" }; db.PmSchedules.Add(s); schedByCode[code] = s; report.Created("PM schedule"); }
            else report.Updated("PM schedule");
            s.LegacyRef = legacyRef;
            book.Made("PM schedule", legacyRef);
            return s;
        }
        // Timing, task, multiple-PM rules: the same for single-target schedules and rounds.
        void Apply(PmSchedule s, LPmSchedule p, PmTask task)
        {
            s.Name = Split(p.PMName, s.Code).Title;
            s.PmTaskId = task.Id; s.TradeId = Trade(p.PMWOTrade); s.Priority = Priority(p.workpriority);
            s.WorkPeriodDays = Math.Clamp(p.PeriodDays ?? 1, 1, 366); s.GenerationCount = Math.Max(0, p.PMCounter ?? 0); s.IsActive = Active(p.PMActive);
            s.StartDate = Day(p.StartDate) ?? Day(p.TargetStartDate) ?? Day(p.NextDate) ?? today;
            s.LastDueDate = Day(p.TargetStartDate); s.NextDueDate = Day(p.NextDate);
            switch (K(p.TypePMgen))
            {
                case "3":
                    s.Type = PmScheduleType.DayOfWeekInMonth; s.Basis = PmBasis.Scheduled; s.Frequency = Math.Max(1, p.Frequency ?? 1); s.Unit = FrequencyUnit.Month;
                    s.WeekOfMonth = Math.Clamp((p.WeekofMonth ?? 0) + 1, 1, 5); s.DayOfWeek = (DayOfWeek)Math.Clamp((p.DayofWeek ?? 2) - 1, 0, 6); // VB weekday: 1 = Sunday
                    break;
                case "4" or "5":
                    s.Type = PmScheduleType.DateOfMonth; s.Basis = PmBasis.Scheduled; s.Frequency = Math.Max(1, p.Frequency ?? 1); s.Unit = FrequencyUnit.Month;
                    s.DayOfMonth = (Day(p.NextDate) ?? Day(p.TargetStartDate) ?? s.StartDate).Day; s.WholeMonth = K(p.TypePMgen) == "5";
                    break;
                default:
                    s.Type = PmScheduleType.FixedInterval; s.Basis = K(p.TypePMgen) == "2" ? PmBasis.Actual : PmBasis.Scheduled;
                    (s.Frequency, s.Unit) = Interval(p.FreqUnits, p.Frequency);
                    break;
            }
            var rules = w.MultiplePm.Where(m => ci.Equals(K(m.MPMNo), K(p.PMNo)) && m.MTaskSeq is > 1).GroupBy(m => K(m.MTaskNo), ci)
                .Select(g => (Task: taskByCode.GetValueOrDefault(g.Key), Nth: g.Max(x => x.MTaskSeq!.Value))).Where(r => r.Task is not null && r.Task.Id != task.Id).ToList();
            s.ExtraTasks.RemoveAll(e => rules.All(r => r.Task!.Id != e.PmTaskId));
            foreach (var (mt, nth) in rules)
            {
                var existing = s.ExtraTasks.FirstOrDefault(e => e.PmTaskId == mt!.Id);
                if (existing is null) { s.ExtraTasks.Add(new PmScheduleTask { PmScheduleId = s.Id, PmTaskId = mt!.Id, EveryNth = nth }); report.Created("Multiple-PM rule"); }
                else existing.EveryNth = nth;
            }
        }
        // The parts of the rounds split by site (pm:{PMNo}@{site}), by PM. A round this run can't rebuild (its task or all its assets not found,
        // or the round column not read) has each part it had seen as it is, so a sync keeps them; one it rebuilds sees the parts it makes.
        var splitRefs = schedules.Select(s => s.LegacyRef).OfType<string>().Where(r => r.StartsWith("pm:", StringComparison.OrdinalIgnoreCase) && r.Contains('@'))
            .GroupBy(r => r[3..r.LastIndexOf('@')], ci).ToDictionary(g => g.Key, g => g.ToList(), ci);
        void SeeSplits(string pmNo)
        {
            foreach (var r in splitRefs.GetValueOrDefault(pmNo) ?? [])
            {
                book.Seen("PM schedule", r);
                book.Made("PM schedule", r); // the part stays as it is, standing for 4CSQL's round
            }
        }
        var roundsUnknown = w.Skipped.Contains("pmschedule.ismultipleasset");
        foreach (var p in w.PmSchedules.Where(p => !string.IsNullOrWhiteSpace(p.PMNo)))
        {
            book.Seen("PM schedule", $"pm:{K(p.PMNo)}");
            if (string.IsNullOrWhiteSpace(p.ChecklistNo) || !taskByCode.TryGetValue(K(p.ChecklistNo), out var task))
            {
                SeeSplits(K(p.PMNo));
                report.Warn($"PM {p.PMNo}: PM task '{p.ChecklistNo}' not found, skipped.");
                continue;
            }
            if (roundsUnknown) SeeSplits(K(p.PMNo)); // which PMs are rounds is unknown: a part of a round may be read as a single PM below
            if (w.MultiAssetPmNos.Contains(K(p.PMNo)))
            {
                // A round (multi-asset PM): one work order per cycle covering the listed assets, in order.
                var listed = w.PmScheduleAssets.Where(a => ci.Equals(K(a.PMNo), K(p.PMNo))).OrderBy(a => a.SeqNo ?? 0).Select(a => K(a.AssetNo)).Where(a => a.Length > 0).Distinct(ci).ToList();
                var known = listed.Where(a => assetByNumber.ContainsKey(a)).ToList();
                if (known.Count < listed.Count) report.Warn($"PM {p.PMNo}: {listed.Count - known.Count} of its {listed.Count} assets were not found and are left out.");
                if (known.Count == 0) { SeeSplits(K(p.PMNo)); report.Warn($"PM {p.PMNo}: none of its assets were found, skipped."); continue; }
                var splits = RoundImport.SplitBySite(Trunc(K(p.PMNo), 50)!, known.Select(a => (a, siteCodeById.GetValueOrDefault(assetByNumber[a].SiteId) ?? "")).ToList());
                if (splits.Count > 1) report.Warn($"PM {p.PMNo}: its assets are in {splits.Count} sites; imported as {string.Join(", ", splits.Select(x => x.Code))}.");
                var parts = new List<PmSchedule>();
                var anyNew = false;
                foreach (var part in splits)
                {
                    var rows = Rows(part.Code, p, part.AssetNos.Count);
                    await b.StartGroupAsync(rows, "A PM round, its rules and its assets");
                    anyNew |= !schedByCode.ContainsKey(part.Code);
                    var partRef = splits.Count == 1 ? $"pm:{K(p.PMNo)}" : $"pm:{K(p.PMNo)}@{part.SiteCode}";
                    book.Seen("PM schedule", partRef);
                    var rs = Upsert(part.Code, partRef);
                    rs.SiteId = assetByNumber[part.AssetNos[0]].SiteId; rs.LocationId = null; rs.AssetId = null;
                    var ids = part.AssetNos.Select(a => assetByNumber[a].Id).ToList();
                    rs.Assets.RemoveAll(x => !ids.Contains(x.AssetId));
                    for (var i = 0; i < ids.Count; i++)
                    {
                        var have = rs.Assets.FirstOrDefault(x => x.AssetId == ids[i]);
                        if (have is null) rs.Assets.Add(new PmScheduleAsset { PmScheduleId = rs.Id, AssetId = ids[i], Sequence = i + 1 });
                        else have.Sequence = i + 1;
                    }
                    Apply(rs, p, task);
                    parts.Add(rs);
                    await b.KeepAsync(rows);
                    await b.EndGroupAsync();
                }
                roundsByPmNo[K(p.PMNo)] = parts;
                if (anyNew) report.Created("PM round"); else report.Updated("PM round"); // once per legacy multi-asset PM
                continue;
            }
            // TypePM 1 = asset, 2 = location, 3 = section (a legacy department, imported as an Area location); a location, when given, is more specific.
            var sectionNo = w.PmSections.GetValueOrDefault(K(p.PMNo));
            var place = Place(p.SiteCode, K(p.TypePM) is "2" or "3" ? null : p.AssetNo, p.PhyLocationNo, sectionNo);
            if (place is null) { report.Warn($"PM {p.PMNo}: neither asset '{p.AssetNo}', location '{p.PhyLocationNo}' nor section '{sectionNo}' was found, skipped."); continue; }
            var single = Rows(Trunc(K(p.PMNo), 50)!, p, 0);
            await b.StartGroupAsync(single, "A PM schedule and its rules");
            var s = Upsert(Trunc(K(p.PMNo), 50)!, $"pm:{K(p.PMNo)}");
            s.SiteId = place.Value.site.Id; s.LocationId = place.Value.loc; s.AssetId = place.Value.asset;
            Apply(s, p, task);
            await b.KeepAsync(single);
            await b.EndGroupAsync();
        }
        foreach (var lm in w.Meters.Where(m => !string.IsNullOrWhiteSpace(m.MeterNo)))
        {
            book.Seen("PM schedule", $"meterpm:{Trunc(K(lm.MeterNo), 50)}");
            if (!meterByCode.TryGetValue(K(lm.MeterNo), out var meter)) continue;
            var taskCode = new[] { lm.PMIncTaskNo, lm.PMLowTaskNo, lm.PMUppTaskNo }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            if (taskCode is null || !taskByCode.TryGetValue(K(taskCode), out var task)) { report.Warn($"Meter {lm.MeterNo}: no PM task found, meter imported without a schedule."); continue; }
            var place = Place(lm.SiteCode, lm.AssetNo, null)!.Value;
            var code = schedByCode.TryGetValue(meter.Code, out var clash) && clash.LegacyRef != $"meterpm:{meter.Code}" ? Trunc($"{meter.Code}-PM", 50)! : meter.Code;
            var s = Upsert(code, $"meterpm:{meter.Code}");
            var threshold = (lm.MeterType ?? "").Trim().StartsWith("T", StringComparison.OrdinalIgnoreCase);
            s.Name = meter.Name; s.SiteId = place.site.Id; s.LocationId = place.loc; s.AssetId = place.asset; s.PmTaskId = task.Id; s.TradeId = Trade(lm.PMWOTrade);
            s.Type = PmScheduleType.Meter; s.MeterId = meter.Id; s.MeterTrigger = threshold ? MeterTrigger.Threshold : MeterTrigger.Incremental;
            s.MeterInterval = Dec(lm.IncFreq); s.NextDueReading = threshold ? null : Dec(lm.IncPMDue);
            s.LowerLimit = threshold ? Dec(lm.Lowerlimit) : null; s.UpperLimit = threshold ? Dec(lm.UpperLimit) : null;
            s.LowerTaskId = !string.IsNullOrWhiteSpace(lm.PMLowTaskNo) && taskByCode.TryGetValue(K(lm.PMLowTaskNo), out var lt) ? lt.Id : null;
            s.UpperTaskId = !string.IsNullOrWhiteSpace(lm.PMUppTaskNo) && taskByCode.TryGetValue(K(lm.PMUppTaskNo), out var ut) ? ut.Id : null;
            s.Basis = lm.PMType == 2 ? PmBasis.Scheduled : PmBasis.Actual; // guide: "Actual" is the default meter PM type
            s.TimeBased = !threshold && lm.TimeBased is not (null or 0);
            (s.Frequency, s.Unit) = Interval(lm.FreqUnits, lm.Frequency);
            s.NextDueDate = s.TimeBased ? Day(lm.NextDate) : null; s.StartDate = Day(lm.NextDate) ?? today;
            s.GenerationCount = Math.Max(0, lm.PMCounter ?? 0); s.IsActive = Active(lm.PMActive);
            await b.KeepAsync();
        }
        await b.FlushAsync();

        // ---------- Link historical PM work orders to their schedule ----------
        // Read untracked (a big import has hundreds of thousands): each is tracked again when linked, and let go once saved.
        var byNumber = await db.WorkOrders.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId && !x.IsDeleted && x.LegacyRef != null && x.PmScheduleId == null)
            .ToDictionaryAsync(x => x.Number, ci, ct);
        var usedDue = (await db.WorkOrders.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.PmScheduleId != null && x.PmDueDate != null)
            .Select(x => new { S = x.PmScheduleId!.Value, D = x.PmDueDate!.Value }).ToListAsync(ct)).Select(x => (x.S, x.D)).ToHashSet();
        foreach (var lw in w.WorkOrders.Where(x => !string.IsNullOrWhiteSpace(x.PMNo)))
        {
            if (!byNumber.TryGetValue(K(lw.WorkorderNo), out var wo)) continue;
            // A split round links each work order to the part for its own site.
            var s = roundsByPmNo.TryGetValue(K(lw.PMNo), out var parts) ? parts.FirstOrDefault(x => x.SiteId == wo.SiteId) ?? parts[0] : schedByCode.GetValueOrDefault(K(lw.PMNo));
            if (s is null) continue;
            b.Track(wo);
            wo.PmScheduleId = s.Id;
            wo.PmTaskId = !string.IsNullOrWhiteSpace(lw.TaskNo) && taskByCode.TryGetValue(K(lw.TaskNo), out var t) ? t.Id : s.PmTaskId;
            if (Day(lw.PMTarStartDate) is { } due && usedDue.Add((s.Id, due))) wo.PmDueDate = due;
            report.Updated("PM work order link");
            await b.ReleaseAsync(wo);
        }
        // The latest linked work order becomes each schedule's "last work order".
        foreach (var s in schedByCode.Values.Where(s => s.LegacyRef != null))
        {
            var last = byNumber.Values.Where(x => x.PmScheduleId == s.Id).OrderByDescending(x => x.CreatedAt).FirstOrDefault();
            if (last is null || s.LastWorkOrderId == last.Id) continue;
            b.Track(s);
            s.LastWorkOrderId = last.Id;
            await b.KeepAsync();
        }
        await b.EndAsync();
    }
}
