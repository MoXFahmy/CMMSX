using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>A permit to ask for: the type, what the work is, and the holder (an employee, a contractor company, or only a name).</summary>
public sealed record PermitRequestInput(Guid PermitTypeId, string? Description, Guid? HolderEmployeeId, Guid? HolderCompanyId, string? HolderName, string? HolderPhone);

/// <summary>A move with nothing to add; <c>RowVersion</c> is the one the screen showed (left out = no check).</summary>
public sealed record PermitVersionInput(string? RowVersion);

/// <summary>Suspend or cancel: the reason (≤ 500) and the row version the screen showed.</summary>
public sealed record PermitReasonInput(string? Reason, string? RowVersion);

public sealed record GasReadingInput(string? Name, decimal? Value);

/// <summary>A gas test: the instrument, when it was taken (later than now counts as now; left out = now) and the readings by name.</summary>
public sealed record GasTestInput(string? Instrument, DateTimeOffset? TakenAt, List<GasReadingInput>? Readings);

public sealed record PermitFilter(string? Status, Guid? TypeId, Guid? SiteId, DateOnly? From, DateOnly? To, string? Waiting, int? Page);

public sealed record PermitRow(Guid Id, string Number, PermitStatus Status, Guid PermitTypeId, string TypeCode, string TypeName, Guid WorkOrderId, string WorkOrderNumber,
    string WorkOrderTitle, Guid SiteId, string SiteName, string HolderName, DateTimeOffset RequestedAt, DateTimeOffset? IssuedAt, DateTimeOffset? ValidTo, int TimesSuspended);

public sealed record PermitWorkView(Guid Id, string Number, string Title, WorkOrderStatus Status);

public sealed record PermitPlace(Guid Id, string Name);

public sealed record PermitHolderView(Guid? EmployeeId, Guid? CompanyId, string? CompanyName, string Name, string? Phone);

/// <summary>Who moved the permit and when; the suspend reason in the reader's language when CMX wrote it, as written otherwise.</summary>
public sealed record PermitHistoryView(DateTimeOffset RequestedAt, string RequestedByName, DateTimeOffset? ApprovedAt, string? ApprovedByName, DateTimeOffset? IssuedAt,
    string? IssuedByName, DateTimeOffset? FirstIssuedAt, DateTimeOffset? ValidTo, DateTimeOffset? SuspendedAt, string? SuspendedByName, string? SuspendReason,
    DateTimeOffset? ClosedAt, string? ClosedByName, string? CloseNote, DateTimeOffset? CancelledAt, string? CancelledByName, string? CancelReason,
    int TimesSuspended, int TimesExpired);

public sealed record PermitGasTestView(Guid Id, DateTimeOffset TakenAt, string TakenByName, string? Instrument, List<GasValue> Readings, bool Passed);

public sealed record PermitSignatureView(Guid Id, int Round, PermitSignatureRole Role, string? RoleName, string SignedByName, DateTimeOffset SignedAt, Guid? AttachmentId);

public sealed record PermitDetail(Guid Id, string Number, PermitStatus Status, string? Description, int Round, string RowVersion, PermitTypeView Type,
    PermitWorkView WorkOrder, PermitPlace Site, PermitPlace? Area, PermitPlace? Asset, PermitHolderView Holder, PermitHistoryView History,
    List<PermitGasTestView> GasTests, List<PermitSignatureView> Signatures, List<PermitAnswerItem> Answers,
    bool CanApprove, bool CanIssue, bool CanSuspend, bool CanClose, bool CanCancel,
    bool NeedsQualifications, string? ContractorNote);

/// <summary>
/// 0.40.0 permits to work (spec §1 Moves): the list and one permit (<c>workorders.view</c>), requesting one on a work order
/// (<c>workorders.execute</c>), approve (<c>permits.approve</c>, never the requester), issue and re-issue (<c>permits.issue</c>, never the
/// holder: answers, gas test, validity and signatures in one transaction), suspend (<c>permits.issue</c> or the holder's own user), close with the
/// hand-back (<c>permits.issue</c>), cancel (the requester, <c>permits.approve</c> or <c>permits.issue</c>) and gas tests (<c>permits.issue</c>).
/// A key acts for a service account, which reads permits but never approves, issues, suspends, closes or signs. A permit leaving Issued holds
/// running work (<see cref="SafetyHold"/>); a request on running work does too (B2). Signature pictures are attachments of the permit, stored
/// only through these routes (the general upload refuses "Permit").
/// </summary>
public static class PermitEndpoints
{
    internal const string WrongStatus = "This permit is {0}, so it can't be {1}.";
    internal const string NoGasTestNow = "This permit is {0}, so no gas test can be recorded.";
    internal const string ByAPerson = "A permit is signed by a person.";
    internal const string Changed = "This permit was changed by someone else. Reload to see the change.";
    internal const string OwnRequest = "You can't approve a permit you requested.";
    internal const string OwnPermit = "You can't issue a permit you hold.";
    internal const string OwnClose = "You can't close a permit you hold.";
    internal const string TestBeforeRequest = "The test can't be before the permit was requested.";
    internal const string TestInFuture = "The test can't be in the future.";
    internal const string TooManyExtraReadings = "A gas test can have at most {0} extra readings.";
    internal const int MaxExtraReadings = 6;
    internal const string AddSignatures = "Add every signature: {0}.";
    internal const string AlreadyLive = "This work order already has a live {0} permit: {1}.";
    internal const string ContractorCompany = "Choose a contractor company.";
    internal const string UnknownEmployee = "Unknown employee.";
    internal const string GiveReason = "Give a reason.";
    internal const string AnswersUnreadable = "The answers could not be read.";
    internal const string GasTestUnreadable = "The gas test could not be read.";
    internal const string ValidToUnreadable = "Valid until could not be read.";
    internal const string IssuerRole = "Issuer";
    internal const string ReceiverRole = "Receiver";
    internal const string HandBackRole = "Hand-back";
    internal const string HolderLabel = "Holder";

    private const long MaxSignatureBytes = 25 * 1024 * 1024;

    private static readonly JsonSerializerOptions FormJson = new(JsonSerializerOptions.Web) { Converters = { new JsonStringEnumConverter() } };

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("").WithTags("Permits");

        g.MapGet("/permits", ListAsync).RequirePermission(Permissions.WorkOrdersView);
        g.MapGet("/permits/{id:guid}", DetailAsync).RequirePermission(Permissions.WorkOrdersView);
        g.MapPost("/work-orders/{id:guid}/permits", RequestAsync).RequirePermission(Permissions.WorkOrdersExecute);
        g.MapPost("/permits/{id:guid}/approve", ApproveAsync).RequirePermission(Permissions.PermitsApprove);
        g.MapPost("/permits/{id:guid}/issue", IssueAsync).RequirePermission(Permissions.PermitsIssue).DisableAntiforgery();
        g.MapPost("/permits/{id:guid}/suspend", SuspendAsync).RequireAuthorization();
        g.MapPost("/permits/{id:guid}/close", CloseAsync).RequirePermission(Permissions.PermitsIssue).DisableAntiforgery();
        g.MapPost("/permits/{id:guid}/cancel", CancelAsync).RequireAuthorization();
        g.MapPost("/permits/{id:guid}/gas-tests", GasTestAsync).RequirePermission(Permissions.PermitsIssue);
    }

    // ---------------- Reading ----------------

    private static async Task<PagedResult<PermitRow>> ListAsync([AsParameters] PermitFilter f, CmmsDbContext db, ITenantContext ctx, PermissionService perms, CancellationToken ct)
    {
        var q = db.Permits.AsNoTracking();
        // The bell's link: exactly what the bell counts (Task 7's one rule).
        if (string.Equals(f.Waiting, "me", StringComparison.OrdinalIgnoreCase))
            q = PermitNotices.WaitingFor(q, db.PermitTypes, await PermitNotices.EmployeesOfAsync(db, ctx.TenantId!.Value, ctx.UserId!.Value, ct),
                await perms.GetAsync(ctx.UserId!.Value), ctx.UserId!.Value);
        if (string.Equals(f.Status, "live", StringComparison.OrdinalIgnoreCase))
            q = q.Where(p => p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended);
        else if (Enum.TryParse<PermitStatus>(f.Status, true, out var status)) q = q.Where(p => p.Status == status);
        if (f.TypeId is { } type) q = q.Where(p => p.PermitTypeId == type);
        if (f.SiteId is { } site) q = q.Where(p => p.SiteId == site);
        if (f.From is not null || f.To is not null)
        {
            // The organization's days, in its time zone.
            var zone = Sla.Zone((await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings.TimeZone);
            if (f.From is { } from) { var start = ActivityEndpoints.DayStart(from, zone); q = q.Where(p => p.RequestedAt >= start); }
            if (f.To is { } to) { var end = ActivityEndpoints.DayStart(to.AddDays(1), zone); q = q.Where(p => p.RequestedAt < end); }
        }
        var page = await q.OrderByDescending(p => p.RequestedAt).ThenByDescending(p => p.Number)
            .Select(p => new { p.Id, p.Number, p.Status, p.PermitTypeId, p.WorkOrderId, p.SiteId, p.HolderName, p.RequestedAt, p.IssuedAt, p.ValidTo, p.TimesSuspended })
            .ToPagedAsync(f.Page ?? 1, 50, ct);

        var typeIds = page.Items.Select(p => p.PermitTypeId).Distinct().ToList();
        var tenant = db.CurrentTenantId;
        // A type deleted since still names its permits (the organization matched by hand).
        var types = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenant && typeIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Code, t.Name, t.NameAr }).ToDictionaryAsync(t => t.Id, ct);
        var workIds = page.Items.Select(p => p.WorkOrderId).Distinct().ToList();
        var works = await db.WorkOrders.AsNoTracking().Where(w => workIds.Contains(w.Id)).Select(w => new { w.Id, w.Number, w.Title, w.TitleAr }).ToDictionaryAsync(w => w.Id, ct);
        var siteIds = page.Items.Select(p => p.SiteId).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var rows = page.Items.Select(p =>
        {
            var t = types.GetValueOrDefault(p.PermitTypeId);
            var w = works.GetValueOrDefault(p.WorkOrderId);
            return new PermitRow(p.Id, p.Number, p.Status, p.PermitTypeId, t?.Code ?? "", t is null ? "" : Bilingual.Pick(t.Name, t.NameAr), p.WorkOrderId, w?.Number ?? "",
                w is null ? "" : Bilingual.Pick(w.Title, w.TitleAr), p.SiteId, sites.GetValueOrDefault(p.SiteId) ?? "", p.HolderName, p.RequestedAt, p.IssuedAt, p.ValidTo,
                p.TimesSuspended);
        }).ToList();
        return new PagedResult<PermitRow>(rows, page.Total, page.Page, page.PageSize);
    }

    private static async Task<IResult> DetailAsync(Guid id, HttpContext http, CmmsDbContext db, ITenantContext ctx, PermissionService perms, CancellationToken ct)
    {
        var p = await db.Permits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return Results.NotFound();
        var type = await TypeOfAsync(db, p, ct);
        var w = await db.WorkOrders.AsNoTracking().Where(x => x.Id == p.WorkOrderId)
            .Select(x => new { x.Id, x.Number, x.Title, x.TitleAr, x.Status, x.LocationId, x.AssetId }).FirstAsync(ct);
        var siteName = await db.Sites.AsNoTracking().Where(s => s.Id == p.SiteId).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? "";
        var area = w.LocationId is { } location ? await AreaAsync(db, location, ct) : null;
        PermitPlace? asset = null;
        if (w.AssetId is { } assetId)
        {
            // The work order's asset is already the reader's to see; a branch limit must not hide its name here.
            var a = await db.Assets.AllSites().AsNoTracking().Where(x => x.Id == assetId).Select(x => new { x.Id, x.AssetNumber, x.Name, x.NameAr }).FirstOrDefaultAsync(ct);
            if (a is not null) asset = new PermitPlace(a.Id, $"{a.AssetNumber} · {Bilingual.Pick(a.Name, a.NameAr)}");
        }
        var company = p.HolderCompanyId is { } companyId ? await db.Suppliers.AsNoTracking().Where(s => s.Id == companyId).Select(s => s.Name).FirstOrDefaultAsync(ct) : null;
        var tests = await db.PermitGasTests.AsNoTracking().Where(t => t.PermitId == p.Id).OrderByDescending(t => t.TakenAt).ToListAsync(ct);
        var signatures = await db.PermitSignatures.AsNoTracking().Where(s => s.PermitId == p.Id).OrderBy(s => s.Round).ThenBy(s => s.Role).ThenBy(s => s.SignedAt).ToListAsync(ct);

        var me = ctx.UserId!.Value;
        var mine = await perms.GetAsync(me);
        var person = !ApiKeyAuth.IsKey(http.User);
        var holderUser = await HolderUserAsync(db, p, ct);
        var (approve, issue) = (mine.Contains(Permissions.PermitsApprove), mine.Contains(Permissions.PermitsIssue));
        var needsQualifications = await NeedsQualificationsAsync(db, type, ct);

        return Results.Ok(new PermitDetail(p.Id, p.Number, p.Status, p.Description, p.Round, Convert.ToBase64String(p.RowVersion),
            new PermitTypeView(type.Id, type.Code, type.Name, type.NameAr, type.GasTestRequired, type.GasReadings, type.MaxValidityHours, type.NeedsApproval, type.Questions,
                type.ExtraSignatures, type.IsActive && !type.IsDeleted, type.Sequence, Convert.ToBase64String(type.RowVersion), type.QualificationIds ?? []),
            new PermitWorkView(w.Id, w.Number, Bilingual.Pick(w.Title, w.TitleAr), w.Status), new PermitPlace(p.SiteId, siteName), area, asset,
            new PermitHolderView(p.HolderEmployeeId, p.HolderCompanyId, company, p.HolderName, p.HolderPhone),
            new PermitHistoryView(p.RequestedAt, p.RequestedByName, p.ApprovedAt, p.ApprovedByName, p.IssuedAt, p.IssuedByName, p.FirstIssuedAt, p.ValidTo, p.SuspendedAt,
                p.SuspendedByName, ShownReason(p.SuspendReason), p.ClosedAt, p.ClosedByName, p.CloseNote, p.CancelledAt, p.CancelledByName, ShownReason(p.CancelReason), p.TimesSuspended,
                p.TimesExpired),
            tests.Select(t => new PermitGasTestView(t.Id, t.TakenAt, t.TakenByName, t.Instrument, t.Readings, t.Passed)).ToList(),
            signatures.Select(s => new PermitSignatureView(s.Id, s.Round, s.Role, ShownRole(type, s), s.SignedByName, s.SignedAt, s.AttachmentId)).ToList(),
            p.Answers,
            CanApprove: person && approve && p.Status == PermitStatus.Requested && type.NeedsApproval && PermitRules.MayApprove(me, p.RequestedById),
            CanIssue: person && issue && Issuable(p, type) && PermitRules.MayIssue(me, holderUser),
            CanSuspend: person && p.Status == PermitStatus.Issued && (issue || holderUser == me),
            CanClose: person && issue && (p.Status is PermitStatus.Issued or PermitStatus.Suspended) && PermitRules.MayIssue(me, holderUser),
            CanCancel: (p.Status is PermitStatus.Requested or PermitStatus.Approved) && (p.RequestedById == me || approve || issue),
            NeedsQualifications: needsQualifications,
            ContractorNote: needsQualifications && p.HolderCompanyId is not null ? Translator.T(QualificationRules.ContractorNote) : null));
    }

    /// <summary>
    /// The permit type "has qualifications" (0.41.0): at least one qualification in its list is active (inactive and deleted ones are not checked
    /// anywhere, so they don't make a type need a picked holder either). No query for a type with an empty list.
    /// </summary>
    private static async Task<bool> NeedsQualificationsAsync(CmmsDbContext db, PermitType type, CancellationToken ct) =>
        type.QualificationIds is { Count: > 0 } ids && await db.Qualifications.AsNoTracking().AnyAsync(q => ids.Contains(q.Id) && q.IsActive, ct);

    /// <summary>The area of a work order's location: its top-level location on the site (C20).</summary>
    private static async Task<PermitPlace?> AreaAsync(CmmsDbContext db, Guid locationId, CancellationToken ct) =>
        (await PermitBoard.AreasAsync(db, [locationId], ct)).GetValueOrDefault(locationId);

    /// <summary>
    /// A reason CMX wrote, in the reader's language: the suspend reasons "Validity ended" and "Gas test out of limits: …", and the cancel reason
    /// "Work order cancelled". One a person wrote shows as written.
    /// </summary>
    private static string? ShownReason(string? reason) =>
        reason is not null && (reason == PermitNotices.ValidityEnded || reason == PermitGate.AutoCancelReason
                               || reason.StartsWith(PermitRules.GasOutOfLimits[..PermitRules.GasOutOfLimits.IndexOf('{')], StringComparison.Ordinal))
            ? Translator.T(reason) : reason;

    private static string? ShownRole(PermitType type, PermitSignature s) => s.Role switch
    {
        PermitSignatureRole.Extra => type.ExtraSignatures.FirstOrDefault(r => r.Name == s.RoleName) is { } role ? Bilingual.Pick(role.Name, role.NameAr) : s.RoleName,
        PermitSignatureRole.Issuer or PermitSignatureRole.CloseIssuer => Translator.T(IssuerRole),
        PermitSignatureRole.Receiver => Translator.T(ReceiverRole),
        _ => Translator.T(HandBackRole),
    };

    // ---------------- Request ----------------

    private static async Task<IResult> RequestAsync(Guid id, PermitRequestInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct)
    {
        await WorkOrderEndpoints.RequireOpenAsync(db, id, ct);
        // An inactive type may still be asked for when the work order requires it; otherwise it is unknown, as a newly chosen inactive item is.
        var type = await db.PermitTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == input.PermitTypeId, ct);
        if (type is null || (!type.IsActive && !await db.WorkOrderPermitRequirements.AnyAsync(r => r.WorkOrderId == id && r.PermitTypeId == type.Id, ct)))
            throw new DomainException(SafetyPlanEndpoints.UnknownPermitType);
        if (await db.Permits.Where(p => p.WorkOrderId == id && p.PermitTypeId == type.Id && (p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved
                || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended)).Select(p => p.Number).FirstOrDefaultAsync(ct) is { } live)
            throw new DomainException(string.Format(AlreadyLive, Bilingual.Pick(type.Name, type.NameAr), live));

        var employee = input.HolderEmployeeId is { } employeeId
            ? await db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => new { e.FullName, e.Phone }).FirstOrDefaultAsync(ct) ?? throw new DomainException(UnknownEmployee)
            : null;
        string? companyName = null;
        if (input.HolderCompanyId is { } companyId)
        {
            var company = await db.Suppliers.AsNoTracking().Where(s => s.Id == companyId).Select(s => new { s.Name, s.IsContractor }).FirstOrDefaultAsync(ct);
            if (company is not { IsContractor: true }) throw new DomainException(ContractorCompany);
            companyName = company.Name;
        }
        // B2: a type that needs qualifications is held by a person from the list or a contractor company, never by a typed name (an error on the holder field).
        if (input.HolderEmployeeId is null && input.HolderCompanyId is null && await NeedsQualificationsAsync(db, type, ct))
            return NameOnly();
        var holder = input.HolderName.Clean() ?? employee?.FullName ?? companyName;
        var phone = input.HolderPhone.Clean() ?? employee?.Phone.Clean();
        var description = input.Description.Clean();
        var v = new Validator().Required("holderName", holder, HolderLabel, 200).MaxLength("holderPhone", phone, "Phone", 50).MaxLength("description", description, "Description", 1000);
        if (!v.IsValid) return v.Problem();

        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        var (sequence, prefix) = Numbering.For(settings, null, NumberKind.Permit);
        return await Atomic.RunAsync<IResult>(db, async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            var w = await db.WorkOrders.FirstAsync(x => x.Id == id, tk);
            var number = await Numbering.NextAsync(db, sequence, prefix, 5,
                n => db.Permits.AllSites().AnyAsync(p => p.Number == n, tk),
                start => db.Permits.AllSites().Where(p => p.Number.StartsWith(start)).Select(p => p.Number).ToListAsync(tk), tk);
            var p = new Permit
            {
                Number = number, WorkOrderId = w.Id, SiteId = w.SiteId, PermitTypeId = type.Id, Status = PermitStatus.Requested, Description = description,
                RequestedAt = DateTimeOffset.UtcNow, RequestedById = ctx.UserId, RequestedByName = Person(ctx), HolderEmployeeId = input.HolderEmployeeId,
                HolderCompanyId = input.HolderCompanyId, HolderName = holder!, HolderPhone = phone,
            };
            db.Permits.Add(p);
            // C7: the request gates the work, so a type the work order doesn't require becomes required.
            if (!await db.WorkOrderPermitRequirements.AnyAsync(r => r.WorkOrderId == w.Id && r.PermitTypeId == type.Id, tk))
                db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = w.Id, PermitTypeId = type.Id, Source = SafetySource.Request });
            await db.SaveChangesAsync(tk);
            var held = await SafetyHold.ApplyAsync(db, ctx, mail, w, PermitGate.AddedHeld, tk);
            return Results.Ok(new { p.Id, p.Number, Held = held });
        }, ct);
    }

    // ---------------- Approve ----------------

    private static async Task<IResult> ApproveAsync(Guid id, PermitVersionInput input, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct)
    {
        PersonOnly(http);
        return await SavingAsync(async () =>
        {
            var p = await LoadAsync(db, id, ct);
            await WorkOrderEndpoints.RequireOpenAsync(db, p.WorkOrderId, ct); // closed or cancelled work takes no permit move; completed work still may
            CheckVersion(p, input.RowVersion);
            var type = await TypeOfAsync(db, p, ct);
            if (p.Status != PermitStatus.Requested || !type.NeedsApproval) throw Wrong(p.Status, "approved");
            if (!PermitRules.MayApprove(ctx.UserId!.Value, p.RequestedById)) throw new DomainException(OwnRequest);
            p.Status = PermitStatus.Approved;
            p.ApprovedAt = DateTimeOffset.UtcNow;
            p.ApprovedById = ctx.UserId;
            p.ApprovedByName = Person(ctx);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { p.Id, p.Status });
        });
    }

    // ---------------- Issue and re-issue ----------------

    /// <summary>
    /// One transaction: the answers, the gas test (the one sent, recorded at the issue time, or the latest recorded), the validity and every signature
    /// are checked before anything is stored; any refusal leaves the permit, its rows and the file store as they were.
    /// </summary>
    private static async Task<IResult> IssueAsync(Guid id, HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, CancellationToken ct)
    {
        PersonOnly(req.HttpContext);
        var form = await FormAsync(req, ct);
        return await WithFilesAsync(storage, files => Atomic.RunAsync<IResult>(db, async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            files.NewTry();
            var p = await LoadAsync(db, id, tk);
            await WorkOrderEndpoints.RequireOpenAsync(db, p.WorkOrderId, tk);
            CheckVersion(p, form["rowVersion"]);
            var type = await TypeOfAsync(db, p, tk);
            if (!Issuable(p, type)) throw Wrong(p.Status, p.FirstIssuedAt is null ? "issued" : "re-issued");
            var me = ctx.UserId!.Value;
            if (!PermitRules.MayIssue(me, await HolderUserAsync(db, p, tk))) throw new DomainException(OwnPermit);
            var now = DateTimeOffset.UtcNow;

            var answers = ReadAnswers(form["answers"]);
            // The first No is named in the reader's language.
            if (PermitRules.AnswersProblem(type.Questions.Select(q => new PermitQuestion(Bilingual.Pick(q.Text, q.TextAr), null)).ToList(), answers) is { } answerProblem)
                throw new DomainException(answerProblem);

            // A test sent with the issue keeps the time it was taken (bounded as on its own route); a type with no readings has nothing to judge, so it is ignored.
            PermitGasTest? test = null;
            if (type.GasReadings.Count > 0 && form["gasTest"].ToString().Clean() is { } gasJson)
            {
                var gas = ReadGas(gasJson);
                test = NewTest(type, p.Id, gas, TakenAt(p, gas.TakenAt, now), ctx);
            }
            if (type.GasTestRequired)
            {
                var latest = test ?? await db.PermitGasTests.AsNoTracking().Where(t => t.PermitId == p.Id).OrderByDescending(t => t.TakenAt).FirstOrDefaultAsync(tk);
                if (PermitRules.IssueGasProblem(true, latest?.TakenAt, latest?.Passed ?? false, latest is null ? null : PermitRules.Failures(latest.Readings), now) is { } gasProblem)
                    throw new DomainException(gasProblem);
            }
            // A test out of limits stops the issue even when the type needs none: nobody issues over a reading they just saw fail.
            if (test is { Passed: false }) throw new DomainException(string.Format(PermitRules.GasOutOfLimits, PermitRules.Failures(test.Readings)));

            var (validTo, validityProblem) = PermitRules.Validity(now, ReadValidTo(form["validTo"]), type.MaxValidityHours);
            if (validityProblem is not null) throw new DomainException(validityProblem);
            if (await CheckQualificationsAsync(db, p, type, now, validTo, tk) is { } nameOnly) return nameOnly;

            var wanted = new List<Wanted>
            {
                new(PermitSignatureRole.Issuer, null, Translator.T(IssuerRole), "issuer", Person(ctx)),
                new(PermitSignatureRole.Receiver, null, Translator.T(ReceiverRole), "receiver", Cut(form["receiverName"].ToString().Clean()) ?? p.HolderName),
            };
            for (var i = 0; i < type.ExtraSignatures.Count; i++)
            {
                var role = type.ExtraSignatures[i];
                wanted.Add(new(PermitSignatureRole.Extra, role.Name, Bilingual.Pick(role.Name, role.NameAr), $"extra{i}", Cut(form[$"extraName{i}"].ToString().Clean())));
            }
            CheckSignatures(form, wanted);

            // Everything checked: now the files, the rows and the move.
            p.Round++;
            await SignAsync(db, files, form, p, wanted, now, ctx, tk);
            if (test is not null) db.PermitGasTests.Add(test);
            p.Status = PermitStatus.Issued;
            p.IssuedAt = now;
            p.FirstIssuedAt ??= now;
            p.ValidTo = validTo;
            p.IssuedById = me;
            p.IssuedByName = Person(ctx);
            p.Answers = type.Questions.Select((q, i) => new PermitAnswerItem(q.Text, q.TextAr, answers[i])).ToList();
            await db.SaveChangesAsync(tk);
            files.Keep();
            return Results.Ok(new { p.Id, p.Status, p.Round, p.IssuedAt, p.ValidTo });
        }, ct));
    }

    /// <summary>
    /// 0.41.0: a permit type that needs qualifications is issued (and re-issued) to a holder from the list or a contractor company (B2), and only while
    /// the holder employee and everyone assigned to the work hold each of them, on the organization's day of the issue and on the day the permit's
    /// validity ends. A contractor company is not checked. Refuses with every gap named (no person twice for one qualification). A typed-name holder is
    /// answered, not thrown: the refusal on the holder field (<see cref="NameOnly"/>), for the caller to return.
    /// </summary>
    private static async Task<IResult?> CheckQualificationsAsync(CmmsDbContext db, Permit p, PermitType type, DateTimeOffset now, DateTimeOffset validTo, CancellationToken ct)
    {
        if (!await NeedsQualificationsAsync(db, type, ct)) return null;
        if (p.HolderEmployeeId is null && p.HolderCompanyId is null) return NameOnly();

        var people = new List<Guid>();
        if (p.HolderEmployeeId is { } holder) people.Add(holder);
        people.AddRange(await db.WorkOrderAssignees.AsNoTracking().Where(a => a.WorkOrderId == p.WorkOrderId).Select(a => a.EmployeeId).ToListAsync(ct));
        if (people.Count == 0) return null;

        var needs = await QualificationCheck.MergeAsync(db, [], [new PermitTypeNeed(type.Id, type.Name, type.NameAr, type.QualificationIds ?? [])], ct);
        if (needs.Count == 0) return null;
        var zone = await OrganizationTime.ZoneOfAsync(db, ct);
        var problems = new List<QualificationProblem>();
        foreach (var day in new[] { OrganizationTime.Today(now, zone), OrganizationTime.Today(validTo, zone) }.Distinct())
            foreach (var problem in (await QualificationCheck.CheckAsync(db, needs, people, day, ct)).Problems)
                if (!problems.Any(x => x.EmployeeId == problem.EmployeeId && x.QualificationId == problem.QualificationId)) problems.Add(problem);
        if (problems.Count > 0)
            throw new DomainException(string.Format(QualificationRules.PermitIssue, string.Join("; ", problems.Select(x => x.IssueItem()))));
        return null;
    }

    /// <summary>B2's refusal (0.41.0) as an error on the holder field, in the reader's language: a type that needs qualifications has a typed-name holder.</summary>
    private static IResult NameOnly() => new Validator().When(true, "holderEmployeeId", PermitRules.NameOnlyHolder).Problem();

    private static bool Issuable(Permit p, PermitType type) =>
        p.Status is PermitStatus.Approved or PermitStatus.Suspended || (p.Status == PermitStatus.Requested && !type.NeedsApproval);

    // ---------------- Suspend ----------------

    private static async Task<IResult> SuspendAsync(Guid id, PermitReasonInput input, HttpContext http, CmmsDbContext db, ITenantContext ctx, PermissionService perms,
        EmailOutbox mail, PushOutbox push, CancellationToken ct)
    {
        PersonOnly(http);
        var me = ctx.UserId!.Value;
        var issue = (await perms.GetAsync(me)).Contains(Permissions.PermitsIssue);
        return await SavingAsync(() => Atomic.RunAsync<IResult>(db, async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            var p = await LoadAsync(db, id, tk);
            if (!issue && await HolderUserAsync(db, p, tk) != me) return Results.Forbid();
            CheckVersion(p, input.RowVersion);
            if (p.Status != PermitStatus.Issued) throw Wrong(p.Status, "suspended");
            var reason = input.Reason.Clean() ?? throw new DomainException(GiveReason);
            var v = new Validator().MaxLength("reason", reason, "Reason", 500);
            if (!v.IsValid) return v.Problem();
            Suspend(p, reason, DateTimeOffset.UtcNow, ctx);
            await db.SaveChangesAsync(tk);
            var held = await AfterSuspendAsync(db, ctx, mail, push, p, tk);
            return Results.Ok(new { p.Id, p.Status, Held = held });
        }, ct));
    }

    private static void Suspend(Permit p, string reason, DateTimeOffset at, ITenantContext ctx)
    {
        p.Status = PermitStatus.Suspended;
        p.SuspendedAt = at;
        p.SuspendedById = ctx.UserId;
        p.SuspendedByName = Person(ctx);
        p.SuspendReason = Cut(reason, 500);
        p.TimesSuspended++;
    }

    /// <summary>After a suspension is saved: running work goes on hold ("Permit {0} suspended: {1}") and the people concerned hear.</summary>
    private static async Task<bool> AfterSuspendAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, PushOutbox push, Permit p, CancellationToken ct)
    {
        var w = await db.WorkOrders.FirstAsync(x => x.Id == p.WorkOrderId, ct);
        var held = await SafetyHold.ApplyAsync(db, ctx, mail, w, string.Format(PermitGate.SuspendedHeld, p.Number, p.SuspendReason), ct);
        await PermitNotices.SuspendedAsync(db, ctx, mail, push, p, ct);
        await db.SaveChangesAsync(ct);
        return held;
    }

    // ---------------- Close ----------------

    private static async Task<IResult> CloseAsync(Guid id, HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, EmailOutbox mail, CancellationToken ct)
    {
        PersonOnly(req.HttpContext);
        var form = await FormAsync(req, ct);
        return await WithFilesAsync(storage, files => Atomic.RunAsync<IResult>(db, async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            files.NewTry();
            var p = await LoadAsync(db, id, tk);
            CheckVersion(p, form["rowVersion"]);
            if (p.Status is not (PermitStatus.Issued or PermitStatus.Suspended)) throw Wrong(p.Status, "closed");
            // Four eyes, as on the issue: the holder hands the permit back (the hand-back signature), and someone else closes it.
            if (!PermitRules.MayIssue(ctx.UserId!.Value, await HolderUserAsync(db, p, tk))) throw new DomainException(OwnClose);
            var note = form["note"].ToString().Clean();
            var v = new Validator().MaxLength("note", note, "Note", 500);
            if (!v.IsValid) return v.Problem();
            var wanted = new List<Wanted>
            {
                new(PermitSignatureRole.HandBack, null, Translator.T(HandBackRole), "handBack", Cut(form["handBackName"].ToString().Clean()) ?? p.HolderName),
                new(PermitSignatureRole.CloseIssuer, null, Translator.T(IssuerRole), "issuer", Person(ctx)),
            };
            CheckSignatures(form, wanted);

            var now = DateTimeOffset.UtcNow;
            var leftIssued = p.Status == PermitStatus.Issued;
            await SignAsync(db, files, form, p, wanted, now, ctx, tk);
            p.Status = PermitStatus.Closed;
            p.ClosedAt = now;
            p.ClosedById = ctx.UserId;
            p.ClosedByName = Person(ctx);
            p.CloseNote = note;
            await db.SaveChangesAsync(tk);
            files.Keep();
            // A suspended permit already held the work; one closed while Issued may hold it now.
            var held = leftIssued && await SafetyHold.ApplyAsync(db, ctx, mail, await db.WorkOrders.FirstAsync(x => x.Id == p.WorkOrderId, tk),
                string.Format(PermitGate.ClosedHeld, p.Number), tk);
            return Results.Ok(new { p.Id, p.Status, Held = held });
        }, ct));
    }

    // ---------------- Cancel ----------------

    private static async Task<IResult> CancelAsync(Guid id, PermitReasonInput input, CmmsDbContext db, ITenantContext ctx, PermissionService perms, CancellationToken ct)
    {
        var me = ctx.UserId!.Value;
        var mine = await perms.GetAsync(me);
        var may = mine.Contains(Permissions.PermitsApprove) || mine.Contains(Permissions.PermitsIssue);
        return await SavingAsync(() => Atomic.RunAsync<IResult>(db, async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            var p = await LoadAsync(db, id, tk);
            if (!may && p.RequestedById != me) return Results.Forbid();
            CheckVersion(p, input.RowVersion);
            if (p.Status is not (PermitStatus.Requested or PermitStatus.Approved)) throw Wrong(p.Status, "cancelled");
            var reason = input.Reason.Clean() ?? throw new DomainException(GiveReason);
            var v = new Validator().MaxLength("reason", reason, "Reason", 500);
            if (!v.IsValid) return v.Problem();
            p.Status = PermitStatus.Cancelled;
            p.CancelledAt = DateTimeOffset.UtcNow;
            p.CancelledById = ctx.UserId;
            p.CancelledByName = Person(ctx);
            p.CancelReason = reason;
            // C7: the requirement a request added goes with it, unless another live permit of the type is on the work order.
            var requirement = await db.WorkOrderPermitRequirements
                .FirstOrDefaultAsync(r => r.WorkOrderId == p.WorkOrderId && r.PermitTypeId == p.PermitTypeId && r.Source == SafetySource.Request, tk);
            if (requirement is not null && !await db.Permits.AnyAsync(o => o.Id != p.Id && o.WorkOrderId == p.WorkOrderId && o.PermitTypeId == p.PermitTypeId
                    && (o.Status == PermitStatus.Requested || o.Status == PermitStatus.Approved || o.Status == PermitStatus.Issued || o.Status == PermitStatus.Suspended), tk))
                db.WorkOrderPermitRequirements.Remove(requirement);
            await db.SaveChangesAsync(tk);
            return Results.Ok(new { p.Id, p.Status });
        }, ct));
    }

    // ---------------- Gas tests ----------------

    private static async Task<IResult> GasTestAsync(Guid id, GasTestInput input, HttpContext http, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, PushOutbox push,
        CancellationToken ct)
    {
        PersonOnly(http); // a test is signed for by the person who took it
        return await SavingAsync(() => Atomic.RunAsync<IResult>(db, async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            var p = await LoadAsync(db, id, tk);
            await WorkOrderEndpoints.RequireOpenAsync(db, p.WorkOrderId, tk);
            if (!PermitGate.IsLive(p.Status)) throw new DomainException(string.Format(NoGasTestNow, Word(p.Status)));
            var type = await TypeOfAsync(db, p, tk);
            var now = DateTimeOffset.UtcNow;
            var takenAt = TakenAt(p, input.TakenAt, now);
            var test = NewTest(type, p.Id, input, takenAt, ctx);
            db.PermitGasTests.Add(test);
            // A test out of limits stops the work under an Issued permit at once, whenever it was taken: the reading failed.
            var suspend = !test.Passed && p.Status == PermitStatus.Issued;
            if (suspend) Suspend(p, string.Format(PermitRules.GasOutOfLimits, PermitRules.Failures(test.Readings)), now, ctx);
            await db.SaveChangesAsync(tk);
            if (suspend) await AfterSuspendAsync(db, ctx, mail, push, p, tk);
            return Results.Ok(new { test.Id, test.Passed, Suspended = suspend });
        }, ct));
    }

    /// <summary>
    /// When a gas test was taken: none sent means now; a time up to two minutes ahead (a phone clock running fast) counts as now; one further ahead, or
    /// before the permit was asked for, is refused.
    /// </summary>
    private static DateTimeOffset TakenAt(Permit p, DateTimeOffset? sent, DateTimeOffset now)
    {
        if (sent is not { } at) return now;
        if (at > now.AddMinutes(2)) throw new DomainException(TestInFuture);
        if (at < p.RequestedAt) throw new DomainException(TestBeforeRequest);
        return at > now ? now : at;
    }

    /// <summary>A test of the permit's type: every reading of the type entered, each kept with its unit and limits (in the type's order, others after).</summary>
    private static PermitGasTest NewTest(PermitType type, Guid permitId, GasTestInput input, DateTimeOffset takenAt, ITenantContext ctx)
    {
        var entered = (input.Readings ?? []).Where(r => r.Name.Clean() is not null && r.Value is not null)
            .GroupBy(r => r.Name!.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value!.Value, StringComparer.OrdinalIgnoreCase);
        if (PermitRules.MissingReadings(type.GasReadings, entered.Keys) is { } missing) throw new DomainException(missing);
        var known = type.GasReadings.Select(l => new GasValue(l.Name, l.Unit, l.Min, l.Max, entered[l.Name]));
        var others = entered.Where(e => !type.GasReadings.Any(l => string.Equals(l.Name, e.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(e => new GasValue(Cut(e.Key, SafetyLibraryEndpoints.MaxReadingName)!, "", null, null, e.Value)).ToList();
        if (others.Count > MaxExtraReadings) throw new DomainException(string.Format(TooManyExtraReadings, MaxExtraReadings));
        var values = known.Concat(others).ToList();
        return new PermitGasTest
        {
            PermitId = permitId, TakenAt = takenAt, TakenById = ctx.UserId, TakenByName = Person(ctx), Instrument = Cut(input.Instrument.Clean(), 100), Readings = values,
            Passed = PermitRules.Failures(values) is null,
        };
    }

    // ---------------- Signatures ----------------

    /// <summary>A signature a move needs: its role, the type's role name for an extra one, the words to name it by, its file field and the signer's name.</summary>
    private sealed record Wanted(PermitSignatureRole Role, string? RoleName, string Shown, string Field, string? Name);

    /// <summary>Every wanted signature has a picture and a name, and no picture is too large; checked before any file is stored.</summary>
    private static void CheckSignatures(IFormCollection form, List<Wanted> wanted)
    {
        var missing = wanted.Where(s => FileOf(form, s.Field) is null || string.IsNullOrWhiteSpace(s.Name)).Select(s => s.Shown).ToList();
        if (missing.Count > 0) throw new DomainException(string.Format(AddSignatures, string.Join("; ", missing)));
        if (wanted.Select(s => FileOf(form, s.Field)!).FirstOrDefault(f => f.Length > MaxSignatureBytes) is { } tooLarge)
            throw new DomainException($"{Path.GetFileName(tooLarge.FileName)} is larger than 25 MB.");
    }

    /// <summary>Stores each signature's picture as an attachment of the permit and adds its row in the permit's current round.</summary>
    private static async Task SignAsync(CmmsDbContext db, SignatureFiles files, IFormCollection form, Permit p, List<Wanted> wanted, DateTimeOffset at, ITenantContext ctx,
        CancellationToken ct)
    {
        foreach (var s in wanted)
        {
            var att = await files.SaveAsync(db, p.Id, FileOf(form, s.Field)!, s.Name!, ct);
            db.PermitSignatures.Add(new PermitSignature
            {
                PermitId = p.Id, Round = p.Round, Role = s.Role, RoleName = s.RoleName, SignedByName = s.Name!, SignedAt = at, AttachmentId = att.Id,
                SignedById = s.Role is PermitSignatureRole.Issuer or PermitSignatureRole.CloseIssuer ? ctx.UserId : null,
            });
        }
    }

    private static IFormFile? FileOf(IFormCollection form, string field) => form.Files.GetFile(field) is { Length: > 0 } f ? f : null;

    /// <summary>
    /// The signature pictures of one save that may run more than once (<see cref="Atomic"/> retries after a dropped connection): only the files of the try
    /// that saved stay in the store; every other try's, and all of them when the save fails, are removed.
    /// </summary>
    private sealed class SignatureFiles(IFileStorage storage)
    {
        private readonly List<string> _all = [];
        private List<string> _try = [];
        private List<string> _kept = [];

        public void NewTry() => _try = [];

        public void Keep() => _kept = _try;

        public async Task<Attachment> SaveAsync(CmmsDbContext db, Guid permitId, IFormFile file, string signedBy, CancellationToken ct)
        {
            var att = await AttachmentEndpoints.SaveAttachmentAsync(db, storage, "Permit", permitId, file, ct);
            _all.Add(att.StorageKey);
            _try.Add(att.StorageKey);
            att.IsSignature = true;
            att.SignedBy = signedBy;
            att.Description = $"Signature — {signedBy}";
            att.SafetyRecord = Attachment.PermitSignature; // part of the permit's record: it can't be deleted on its own
            return att;
        }

        public async Task RemoveAsync(bool saved)
        {
            foreach (var key in _all.Except(saved ? _kept : []))
                try { await storage.DeleteAsync(key); } catch { /* the save's own outcome matters more */ }
        }
    }

    private static async Task<IResult> WithFilesAsync(IFileStorage storage, Func<SignatureFiles, Task<IResult>> save)
    {
        var files = new SignatureFiles(storage);
        try
        {
            var result = await SavingAsync(() => save(files));
            await files.RemoveAsync(saved: true);
            return result;
        }
        catch
        {
            await files.RemoveAsync(saved: false);
            throw;
        }
    }

    // ---------------- Shared ----------------

    /// <summary>A save that another person's change got to first answers with the permit's own sentence.</summary>
    private static async Task<IResult> SavingAsync(Func<Task<IResult>> save)
    {
        try { return await save(); }
        catch (DbUpdateConcurrencyException) { throw new DomainException(Changed, 409); }
    }

    private static async Task<Permit> LoadAsync(CmmsDbContext db, Guid id, CancellationToken ct) =>
        await db.Permits.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new BadHttpRequestException("Permit not found.", 404);

    /// <summary>The permit's type, also when it was deleted since (the organization matched by hand).</summary>
    private static Task<PermitType> TypeOfAsync(CmmsDbContext db, Permit p, CancellationToken ct) =>
        db.PermitTypes.IgnoreQueryFilters().AsNoTracking().FirstAsync(t => t.TenantId == p.TenantId && t.Id == p.PermitTypeId, ct);

    /// <summary>The holder's own user: the holder employee's login, when there is one, also when the employee was deleted since (the organization matched by hand).</summary>
    private static async Task<Guid?> HolderUserAsync(CmmsDbContext db, Permit p, CancellationToken ct) =>
        p.HolderEmployeeId is { } employee
            ? await db.Employees.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == p.TenantId && e.Id == employee).Select(e => e.UserId).FirstOrDefaultAsync(ct)
            : null;

    /// <summary>A key acts for a service account, and a permit is approved, issued, suspended, closed and signed by a person.</summary>
    private static void PersonOnly(HttpContext http)
    {
        if (ApiKeyAuth.IsKey(http.User)) throw new DomainException(ByAPerson);
    }

    private static void CheckVersion(Permit p, string? sent)
    {
        if (string.IsNullOrEmpty(sent)) return;
        byte[] version;
        try { version = Convert.FromBase64String(sent); }
        catch (FormatException) { throw new DomainException(Changed, 409); }
        if (!p.RowVersion.AsSpan().SequenceEqual(version)) throw new DomainException(Changed, 409);
    }

    private static DomainException Wrong(PermitStatus status, string move) => new(string.Format(WrongStatus, Word(status), move));

    private static string Word(PermitStatus status) => status switch
    {
        PermitStatus.Requested => "requested",
        PermitStatus.Approved => "approved",
        PermitStatus.Issued => "issued",
        PermitStatus.Suspended => "suspended",
        PermitStatus.Closed => "closed",
        _ => "cancelled",
    };

    private static async Task<IFormCollection> FormAsync(HttpRequest req, CancellationToken ct) =>
        req.HasFormContentType ? await req.ReadFormAsync(ct) : throw new DomainException("Upload must be multipart/form-data.");

    private static List<PermitAnswer> ReadAnswers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        List<PermitAnswer>? answers;
        try { answers = JsonSerializer.Deserialize<List<PermitAnswer>>(text, FormJson); }
        catch (JsonException) { throw new DomainException(AnswersUnreadable); }
        if (answers is null || answers.Any(a => !Enum.IsDefined(a))) throw new DomainException(AnswersUnreadable);
        return answers;
    }

    private static GasTestInput ReadGas(string text)
    {
        try { return JsonSerializer.Deserialize<GasTestInput>(text, FormJson) ?? throw new DomainException(GasTestUnreadable); }
        catch (JsonException) { throw new DomainException(GasTestUnreadable); }
    }

    private static DateTimeOffset? ReadValidTo(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : throw new DomainException(ValidToUnreadable);
    }

    private static string Person(ITenantContext ctx) => Cut(ctx.UserName) ?? "";

    private static string? Cut(string? text, int max = 200) => text is { } t && t.Length > max ? t[..max] : text;
}
