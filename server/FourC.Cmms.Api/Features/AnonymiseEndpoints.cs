using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Anonymising a person who has left (0.25.0): their name is replaced wherever it was copied, their contact details are
/// cleared and their sign-in closed for good; their history, hours and costs stay.
/// </summary>
public static class AnonymiseEndpoints
{
    public sealed record AnonymiseInput(Guid? EmployeeId, Guid? UserId, string? Confirm);

    public const string Inactive = "Make the person inactive first.";
    public const string SignInActive = "Make their sign-in inactive first.";
    public const string Already = "This person is already anonymised.";
    /// <summary>An anonymised sign-in stays closed: it can't be edited or given a password again.</summary>
    public const string Closed = "This sign-in was anonymised and can't be used again.";
    /// <summary>Why an e-mail waiting to go to an anonymised person was never sent.</summary>
    public const string AnonymisedMail = "Not sent: the person was anonymised.";

    /// <summary>
    /// Who is being anonymised: an employee (with their sign-in, if linked) or a sign-in with no employee record. The names
    /// and e-mails are every form they were known by, trimmed.
    /// </summary>
    private sealed record Person(Employee? Employee, AppUser? User, Guid TenantId, string Placeholder, string ConfirmWith, List<string> Names, List<string> Emails)
    {
        public Guid? UserId => User?.Id;
        public string NewEmail => $"anonymised-{User!.Id}@invalid";
    }

    public static void MapAnonymiseEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/anonymise").WithTags("Users").RequirePermission(Permissions.UsersManage);

        g.MapGet("/preview", async (Guid? employeeId, Guid? userId, HttpContext http, CmmsDbContext db, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (await FindAsync(db, employeeId, userId, ct) is not { } p) return Results.NotFound();
            await InsideAsync(http, db, p, ct);
            var same = await SameNameAsync(db, p, ct);
            var records = Blocked(p) is null ? await RunAsync(db, p, same.Count > 0, apply: false, logs.CreateLogger(nameof(AnonymiseEndpoints)), ct) : 0;
            return Results.Ok(new { p.Placeholder, p.ConfirmWith, records, sameNameAs = same, blocked = Blocked(p) is { } b ? Translator.T(b) : null });
        });

        g.MapPost("/", async (AnonymiseInput input, HttpContext http, CmmsDbContext db, IMemoryCache cache, IFileStorage storage, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (await FindAsync(db, input.EmployeeId, input.UserId, ct) is not { } p) return Results.NotFound();
            await InsideAsync(http, db, p, ct);
            if (Blocked(p) is { } blocked) return new Validator().When(true, "confirm", blocked).Problem();
            var typed = input.Confirm?.Trim() ?? "";
            if (!typed.Equals(p.ConfirmWith, StringComparison.OrdinalIgnoreCase) && !typed.Equals(p.Placeholder, StringComparison.OrdinalIgnoreCase))
                return new Validator().When(true, "confirm", Translator.T($"Type {p.ConfirmWith} to confirm.")).Problem();
            var clash = (await SameNameAsync(db, p, ct)).Count > 0;
            var strategy = db.Database.CreateExecutionStrategy();
            var records = 0;
            var log = logs.CreateLogger(nameof(AnonymiseEndpoints));
            var files = new List<string>();
            await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                files.Clear(); // a run again after a dropped connection collects them afresh
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                records = await RunAsync(db, p, clash, apply: true, log, ct, files);
                await CloseAsync(db, cache, p, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
            // Their qualification records' files are deleted only now, after the commit (0.41.0): a run that rolled back keeps rows and files together.
            // Not on the request's token: the rows are gone, so a browser that leaves now must not leave the files behind with nothing to retry them.
            foreach (var key in files)
            {
                try { await storage.DeleteAsync(key, CancellationToken.None); }
                catch (Exception ex) { log.LogWarning(ex, "A stored file of an anonymised person could not be deleted: {Key}", key); }
            }
            return Results.Ok(new { p.Placeholder, records });
        });
    }

    /// <summary>Like every other change to a person's sign-in: only someone whose access covers theirs (a site-limited manager can't).</summary>
    private static async Task InsideAsync(HttpContext http, CmmsDbContext db, Person p, CancellationToken ct)
    {
        if (p.User is { IsServiceAccount: true }) throw new DomainException(ServiceAccountEndpoints.NotPeople);
        if (p.User is not null && await UserAccessRules.OutsideAsync(db, Access.Of(http) ?? UserAccess.Everything, p.User, ct) is { } outside)
            throw new DomainException(outside);
    }

    private static async Task<Person?> FindAsync(CmmsDbContext db, Guid? employeeId, Guid? userId, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId!.Value;
        // A person who left may have been deleted from the list (0.30.0, 0.25.0-3): their record still carries their name, so they are found too.
        var employees = db.Employees.IgnoreQueryFilters().Where(x => x.TenantId == tenantId);
        Employee? e = null;
        if (employeeId is { } eid && (e = await employees.FirstOrDefaultAsync(x => x.Id == eid, ct)) is null) return null;
        // A sign-in that belongs to an employee is anonymised as that employee.
        if (e is null && userId is { } linked) e = await employees.Where(x => x.UserId == linked).OrderBy(x => x.IsDeleted).ThenByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct); // a live record before a deleted one (it keeps its link)
        // A named employee brings only their own linked sign-in; a sign-in sent with them is ignored (0.26.1).
        var uid = employeeId is not null ? e!.UserId : e?.UserId ?? userId;
        var u = uid is { } id ? await db.Users.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsSupportAccount, ct) : null; // the support account is nobody to anonymise (0.30.1)
        if (e is null && u is null) return null;
        var arabic = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId, ct)).Settings.DefaultLanguage == Languages.Arabic;
        var code = e?.Code.Trim() ?? u!.Id.ToString("N")[..6];
        var placeholder = e is not null ? (arabic ? $"موظف سابق {code}" : $"Former employee {code}") : (arabic ? $"مستخدم سابق {code}" : $"Former user {code}");
        var names = new[] { e?.FullName, u?.FullName }.Select(n => n?.Trim()).Where(n => !string.IsNullOrEmpty(n) && n != placeholder)
            .Distinct(StringComparer.OrdinalIgnoreCase).Cast<string>().ToList();
        var emails = new[] { e?.Email, u?.Email }.Select(n => n?.Trim()).Where(n => !string.IsNullOrEmpty(n) && !n.EndsWith("@invalid", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Cast<string>().ToList();
        return new Person(e, u, tenantId, placeholder, code, names, emails);
    }

    private static string? Blocked(Person p) =>
        (p.Employee?.AnonymisedAt ?? (p.Employee is null ? p.User?.AnonymisedAt : null)) is not null ? Already
        : p.Employee is { IsActive: true, IsDeleted: false } || (p.Employee is null && p.User is { IsActive: true }) ? Inactive // deleted counts as having left
        : p.User is { IsActive: true } ? SignInActive
        : null;

    /// <summary>Other people, current or former, known by the same name (ignoring case and spaces).</summary>
    private static async Task<List<string>> SameNameAsync(CmmsDbContext db, Person p, CancellationToken ct)
    {
        if (p.Names.Count == 0) return [];
        var names = p.Names;
        var employeeId = p.Employee?.Id;
        var userId = p.UserId;
        var employees = await db.Employees.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.TenantId == p.TenantId && e.Id != employeeId && (userId == null || e.UserId != userId) && names.Contains(e.FullName.Trim()))
            .Select(e => e.FullName.Trim() + " (" + e.Code + ")").ToListAsync(ct);
        var users = await db.Users.AsNoTracking()
            .Where(u => u.TenantId == p.TenantId && u.Id != userId && !u.IsSupportAccount && names.Contains(u.FullName.Trim()))
            .Select(u => u.FullName.Trim() + " (" + u.Email + ")").ToListAsync(ct);
        return [.. employees.Concat(users).Distinct().Order()];
    }

    /// <summary>
    /// Replaces the name everywhere it was copied, and inside the activity log; with <paramref name="apply"/> false only counts
    /// the rows that would change. Names kept only as text are left when someone else has the same name.
    /// </summary>
    private static async Task<int> RunAsync(CmmsDbContext db, Person p, bool clash, bool apply, ILogger log, CancellationToken ct, List<string>? files = null)
    {
        var total = 0;
        var linked = new HashSet<(string Type, Guid Id)>();
        var column = typeof(AnonymiseEndpoints).GetMethod(nameof(ColumnAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var (entity, property, idProperty) in NameColumns.All)
        {
            var task = (Task<(int Count, List<Guid> ById)>)column.MakeGenericMethod(entity)
                .Invoke(null, [db, p.TenantId, property, idProperty, p.UserId, clash ? new List<string>() : p.Names, p.Placeholder, apply, ct])!;
            var (count, byId) = await task;
            total += count;
            foreach (var id in byId) linked.Add((entity.Name, id));
        }
        // A signature's caption repeats the signer's name ("Signature — Karim Saad", and a lock sign-off's "Locks removed — signed by Karim Saad", 0.40.0).
        if (!clash)
        {
            foreach (var caption in Captions)
            {
                var captions = p.Names.Select(n => string.Format(caption, n)).ToList();
                var signatures = db.Attachments.IgnoreQueryFilters().Where(a => a.TenantId == p.TenantId && a.IsSignature && captions.Contains(a.Description!));
                var replaced = string.Format(caption, p.Placeholder);
                total += apply ? await signatures.ExecuteUpdateAsync(s => s.SetProperty(a => a.Description, replaced), ct) : await signatures.CountAsync(ct);
            }
        }
        total += await PermitHoldersAsync(db, p, clash, apply, ct);
        total += await QualificationRecordsAsync(db, p, apply, files, ct);
        // A request typed by the person with their own e-mail address.
        if (p.Emails.Count > 0)
        {
            var emails = p.Emails;
            var requests = db.WorkRequests.IgnoreQueryFilters().Where(r => r.TenantId == p.TenantId && emails.Contains(r.RequesterEmail!.Trim()));
            total += apply ? await requests.ExecuteUpdateAsync(s => s.SetProperty(r => r.RequesterEmail, (string?)null).SetProperty(r => r.RequesterPhone, (string?)null), ct)
                : await requests.CountAsync(ct);
        }
        // The e-mail log: rows sent to their address, or to their name when no one else shares it (0.26.1). Subjects and bodies stay.
        total += await MailAsync(db, p, clash, apply, ct);
        total += await LogAsync(db, p, clash, linked, apply, ct);
        // Access reviews (0.30.0, R11): names and addresses inside their rows and snapshots; the fingerprint stays as signed.
        var zone = await OrganizationTime.ZoneOfAsync(db, ct);
        total += await AccessReviews.AnonymiseAsync(db, p.TenantId, p.UserId, clash ? [] : p.Names, p.Emails, p.Placeholder, OrganizationTime.Today(DateTimeOffset.UtcNow, zone), apply, log, ct);
        return total;
    }

    /// <summary>
    /// A permit's holder (0.40.0): the permits naming them as the holder employee lose the name and the phone copied from the employee record, also when
    /// someone else shares the name; with no one sharing it, the permits carrying the name typed in (replaced by the name columns just before) lose
    /// their phone too. A dry run counts what the run will change after the name columns.
    /// </summary>
    private static async Task<int> PermitHoldersAsync(CmmsDbContext db, Person p, bool clash, bool apply, CancellationToken ct)
    {
        var employeeId = p.Employee?.Id;
        var typed = clash ? [] : p.Names;
        if (employeeId is null && typed.Count == 0) return 0;
        var placeholder = p.Placeholder;
        var permits = db.Permits.IgnoreQueryFilters().Where(x => x.TenantId == p.TenantId);
        if (apply)
            return await permits.Where(x => ((employeeId != null && x.HolderEmployeeId == employeeId) || (typed.Count > 0 && x.HolderName == placeholder))
                    && (x.HolderPhone != null || x.HolderName != placeholder))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.HolderName, placeholder).SetProperty(x => x.HolderPhone, (string?)null), ct);
        return await permits.Where(x => ((employeeId != null && x.HolderEmployeeId == employeeId) || typed.Contains(x.HolderName.Trim()))
                && (x.HolderPhone != null || (x.HolderName != placeholder && !typed.Contains(x.HolderName.Trim()))))
            .CountAsync(ct);
    }

    /// <summary>
    /// A person's qualification records (0.41.0): the dates stay, the number, the issuing body and the notes go, and their files (attachment rows) are deleted.
    /// The stored files are only named in <paramref name="files"/>: they are deleted after the transaction commits.
    /// </summary>
    private static async Task<int> QualificationRecordsAsync(CmmsDbContext db, Person p, bool apply, List<string>? files, CancellationToken ct)
    {
        if (p.Employee is not { } employee) return 0;
        var records = db.EmployeeQualifications.IgnoreQueryFilters().Where(r => r.TenantId == p.TenantId && r.EmployeeId == employee.Id);
        var ids = await records.Select(r => r.Id).ToListAsync(ct); // two statements: a lifted query must not hold another set (GuardFilterLiftTests)
        if (ids.Count == 0) return 0;
        var attachments = db.Attachments.IgnoreQueryFilters().Where(a => a.TenantId == p.TenantId && a.EntityType == "EmployeeQualification" && ids.Contains(a.EntityId));
        var personal = records.Where(r => r.Number != null || r.IssuedBy != null || r.Notes != null);
        if (!apply) return await personal.CountAsync(ct) + await attachments.CountAsync(ct);
        files?.AddRange(await attachments.Select(a => a.StorageKey).ToListAsync(ct));
        var cleared = await personal.ExecuteUpdateAsync(s => s.SetProperty(r => r.Number, (string?)null).SetProperty(r => r.IssuedBy, (string?)null).SetProperty(r => r.Notes, (string?)null), ct);
        return cleared + await attachments.ExecuteDeleteAsync(ct);
    }

    private static async Task<int> MailAsync(CmmsDbContext db, Person p, bool clash, bool apply, CancellationToken ct)
    {
        var emails = p.Emails;
        var names = clash ? [] : p.Names;
        if (emails.Count == 0 && names.Count == 0) return 0;
        var address = p.User is not null ? p.NewEmail : $"anonymised-{p.Employee!.Id}@invalid";
        var rows = db.OutboundEmails.IgnoreQueryFilters().Where(m => m.TenantId == p.TenantId
            && (emails.Contains(m.ToAddress.Trim()) || (m.ToName != null && names.Contains(m.ToName.Trim()))));
        // Those not sent yet aren't sent to the placeholder address: they end as failed.
        var reason = Translator.T(AnonymisedMail);
        var changed = apply ? await rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.ToAddress, address).SetProperty(m => m.ToName, p.Placeholder)
                .SetProperty(m => m.Status, m => m.Status == EmailStatus.Pending ? EmailStatus.Failed : m.Status)
                .SetProperty(m => m.LastError, m => m.Status == EmailStatus.Pending ? reason : m.LastError)
                // A link e-mail that will never be sent keeps no token (0.30.0).
                .SetProperty(m => m.ProtectedToken, m => m.Status == EmailStatus.Pending ? null : m.ProtectedToken)
                .SetProperty(m => m.HtmlBody, m => m.Status == EmailStatus.Pending && LinkMail.LinkKeys.Contains(m.EventKey) ? "" : m.HtmlBody)
                .SetProperty(m => m.TextBody, m => m.Status == EmailStatus.Pending && LinkMail.LinkKeys.Contains(m.EventKey) ? "" : m.TextBody), ct)
            : await rows.CountAsync(ct);
        // Mail they set going carries their address as its Reply-To (0.26.1): it leaves the rows still in the log. Mail queued afterwards has none.
        var replies = db.OutboundEmails.IgnoreQueryFilters().Where(m => m.TenantId == p.TenantId && m.ReplyTo != null && emails.Contains(m.ReplyTo.Trim()));
        return changed + (apply ? await replies.ExecuteUpdateAsync(s => s.SetProperty(m => m.ReplyTo, (string?)null), ct) : await replies.CountAsync(ct));
    }

    /// <summary>One name column: rows carrying the person's (user) id, then, unless text is off, rows with no id whose text is their name.</summary>
    private static async Task<(int Count, List<Guid> ById)> ColumnAsync<T>(CmmsDbContext db, Guid tenantId, string property, string? idProperty, Guid? userId,
        List<string> names, string placeholder, bool apply, CancellationToken ct) where T : Entity
    {
        var rows = db.Set<T>().IgnoreQueryFilters().Where(x => EF.Property<Guid>(x, "TenantId") == tenantId);
        var count = 0;
        List<Guid> byId = [];
        if (idProperty is not null && userId is { } uid)
        {
            var mine = rows.Where(Id<T>(idProperty, uid));
            byId = await mine.Select(x => x.Id).ToListAsync(ct);
            count += apply ? await mine.ExecuteUpdateAsync(s => s.SetProperty(x => EF.Property<string>(x, property), placeholder), ct) : byId.Count;
        }
        var idType = idProperty is null ? null : typeof(T).GetProperty(idProperty)!.PropertyType;
        if (names.Count > 0 && (idType is null || Nullable.GetUnderlyingType(idType) is not null))
        {
            var text = rows.Where(x => names.Contains(EF.Property<string>(x, property).Trim()));
            if (idProperty is not null) text = text.Where(Id<T>(idProperty, null));
            count += apply ? await text.ExecuteUpdateAsync(s => s.SetProperty(x => EF.Property<string>(x, property), placeholder), ct) : await text.CountAsync(ct);
        }
        return (count, byId);
    }

    /// <summary>x => EF.Property&lt;Guid or Guid?&gt;(x, idProperty) == value (null: rows with no id).</summary>
    private static Expression<Func<T, bool>> Id<T>(string idProperty, Guid? value)
    {
        var x = Expression.Parameter(typeof(T), "x");
        var type = typeof(T).GetProperty(idProperty)!.PropertyType;
        var read = Expression.Call(typeof(EF), nameof(EF.Property), [type], x, Expression.Constant(idProperty));
        return Expression.Lambda<Func<T, bool>>(Expression.Equal(read, Expression.Constant(value, type)), x);
    }

    /// <summary>The captions that repeat a signer's name: a signature's, and a lock sign-off's (0.40.0), in the record and in the activity log.</summary>
    private static readonly string[] Captions = ["Signature — {0}", Safety.Lockout.SignOffCaption];

    /// <summary>Personal values in a person's own employee and user records' entries.</summary>
    private static readonly HashSet<string> Personal = new(StringComparer.OrdinalIgnoreCase)
        { "FullName", "Email", "NormalizedEmail", "UserName", "NormalizedUserName", "Phone", "PhoneNumber", "JobTitle", "Notes" };

    /// <summary>
    /// The activity log: their name in the user column, every personal value in their own records' entries masked, and
    /// elsewhere any value equal to their name or e-mail replaced (names only where no one else shares it, or the entry is a
    /// row that carried their id).
    /// </summary>
    private static async Task<int> LogAsync(CmmsDbContext db, Person p, bool clash, HashSet<(string Type, Guid Id)> linked, bool apply, CancellationToken ct)
    {
        var count = 0;
        var log = db.AuditEntries.IgnoreQueryFilters().Where(a => a.TenantId == p.TenantId);
        if (p.UserId is { } uid)
        {
            var mine = log.Where(a => a.UserId == uid);
            count += apply ? await mine.ExecuteUpdateAsync(s => s.SetProperty(a => a.UserName, p.Placeholder), ct) : await mine.CountAsync(ct);
        }
        if (!clash && p.Names.Count > 0)
        {
            var names = p.Names;
            var unnamed = log.Where(a => a.UserId == null && names.Contains(a.UserName!.Trim()));
            count += apply ? await unnamed.ExecuteUpdateAsync(s => s.SetProperty(a => a.UserName, p.Placeholder), ct) : await unnamed.CountAsync(ct);
        }

        var employeeId = p.Employee?.Id ?? Guid.Empty;
        var userId = p.UserId ?? Guid.Empty;
        // Values are stored JSON-escaped (Arabic as \uXXXX), so both spellings are searched.
        var terms = p.Names.Concat(p.Emails).SelectMany(t => new[] { t, JsonSerializer.Serialize(t)[1..^1] }).Distinct().ToList();
        var candidates = log.Where(a => (a.EntityType == "Employee" && a.EntityId == employeeId) || (a.EntityType == "AppUser" && a.EntityId == userId));
        foreach (var term in terms) { var t = term; candidates = candidates.Union(log.Where(a => a.Changes != null && a.Changes.Contains(t))); }
        var entries = await candidates.Where(a => a.Changes != null).ToListAsync(ct);
        foreach (var entry in entries)
        {
            var own = (entry.EntityType == "Employee" && entry.EntityId == employeeId) || (entry.EntityType == "AppUser" && entry.EntityId == userId);
            var namesHere = !clash || linked.Contains((entry.EntityType, entry.EntityId)) || own;
            var rewritten = Rewrite(entry.Changes!, own, namesHere ? p.Names : [], p.Emails, p.Placeholder);
            if (rewritten == entry.Changes) continue;
            count++;
            if (apply) entry.Changes = rewritten;
        }
        if (!apply) db.ChangeTracker.Clear();
        return count;
    }

    /// <summary>The entry's changes with personal values masked (own records) and the name or e-mail replaced wherever a value equals one.</summary>
    internal static string Rewrite(string changes, bool own, IReadOnlyCollection<string> names, IReadOnlyCollection<string> emails, string placeholder)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(changes); } catch (JsonException) { return changes; }
        if (root is null) return changes;
        if (own && root is JsonObject fields)
            foreach (var (key, value) in fields.ToList())
                if (Personal.Contains(key) && value is JsonObject change)
                    foreach (var side in new[] { "from", "to" })
                        if (change[side] is JsonValue v && v.GetValueKind() != JsonValueKind.Null) change[side] = AuditScope.Masked;
        Replace(root, names, emails, placeholder);
        return JsonNode.DeepEquals(JsonNode.Parse(changes), root) ? changes : root.ToJsonString();
    }

    private static void Replace(JsonNode node, IReadOnlyCollection<string> names, IReadOnlyCollection<string> emails, string placeholder)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, child) in o.ToList())
                {
                    if (child is JsonValue v && v.TryGetValue<string>(out var s) && Swap(s, names, emails, placeholder) is { } swapped) o[key] = swapped;
                    else if (child is not null) Replace(child, names, emails, placeholder);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var s) && Swap(s, names, emails, placeholder) is { } swapped) a[i] = swapped;
                    else if (a[i] is { } child) Replace(child, names, emails, placeholder);
                }
                break;
        }
    }

    private static string? Swap(string value, IReadOnlyCollection<string> names, IReadOnlyCollection<string> emails, string placeholder)
    {
        var v = value.Trim();
        if (names.Any(n => v.Equals(n, StringComparison.OrdinalIgnoreCase))) return placeholder;
        foreach (var caption in Captions)
            if (names.Any(n => v.Equals(string.Format(caption, n), StringComparison.OrdinalIgnoreCase))) return string.Format(caption, placeholder);
        if (emails.Any(e => v.Equals(e, StringComparison.OrdinalIgnoreCase))) return AuditScope.Masked;
        return null;
    }

    /// <summary>Clears the employee's contact details and closes the sign-in for good, then records "Anonymised" with no old values.</summary>
    private static async Task CloseAsync(CmmsDbContext db, IMemoryCache cache, Person p, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (p.Employee is { } e)
        {
            await db.Employees.IgnoreQueryFilters().Where(x => x.Id == e.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.FullName, p.Placeholder).SetProperty(x => x.Email, (string?)null).SetProperty(x => x.Phone, (string?)null)
                .SetProperty(x => x.JobTitle, (string?)null).SetProperty(x => x.Notes, (string?)null).SetProperty(x => x.IsActive, false)
                .SetProperty(x => x.AnonymisedAt, now).SetProperty(x => x.UpdatedAt, now), ct);
            AuditLog.Event(db, "Employee", e.Id, "Anonymised");
        }
        if (p.User is { } u)
        {
            var email = p.NewEmail;
            await db.Users.IgnoreQueryFilters().Where(x => x.Id == u.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.FullName, p.Placeholder).SetProperty(x => x.Email, email).SetProperty(x => x.NormalizedEmail, email.ToUpperInvariant())
                .SetProperty(x => x.UserName, email).SetProperty(x => x.NormalizedUserName, email.ToUpperInvariant())
                .SetProperty(x => x.Phone, (string?)null).SetProperty(x => x.PhoneNumber, (string?)null).SetProperty(x => x.JobTitle, (string?)null)
                .SetProperty(x => x.IsActive, false).SetProperty(x => x.SecurityStamp, Guid.NewGuid().ToString("N")).SetProperty(x => x.AnonymisedAt, now), ct);
            await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == u.Id), ct);
            // Their remembered devices (0.30.0) go with them: nothing is left to recognise the person by.
            await db.KnownDevices.IgnoreQueryFilters().Where(d => d.UserId == u.Id).ExecuteDeleteAsync(ct);
            AuditLog.Event(db, "AppUser", u.Id, "Anonymised");
        }
    }
}
