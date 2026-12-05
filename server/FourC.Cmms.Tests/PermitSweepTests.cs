using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Safety;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 7: the expiry sweep (spec §8.9), the suspended and ending notices, and the bell's "permits waiting for me".</summary>
public class PermitSweepTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private PermitSweep Sweep => fx.Factory!.Services.GetRequiredService<PermitSweep>();

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private static async Task<Guid> WorkAsync(HttpClient admin, Guid site, Guid? location = null, Guid[]? assignees = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Weld the rail", siteId = site, locationId = location, priority = "Medium", type = "Corrective", assigneeIds = assignees ?? [],
        })));

    /// <summary>A running work order that requires a hot-work permit issued an hour ago for seven hours (so it started).</summary>
    private async Task<(Guid Work, Guid Permit)> RunningAsync(Loop.Org org, Guid[]? assignees = null)
    {
        var wo = await WorkAsync(org.Admin, org.Site, org.Location, assignees);
        await RequireAsync(fx, wo, "HOT");
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "InProgress" }));
        return (wo, permit);
    }

    private Task<int> ChangeAsync(Guid permit, Action<Permit> change) =>
        DbAsync(fx, async db =>
        {
            change(await db.Permits.IgnoreQueryFilters().SingleAsync(p => p.Id == permit));
            return await db.SaveChangesAsync();
        });

    private Task<Permit> ReadAsync(Guid permit) => DbAsync(fx, db => db.Permits.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == permit));

    private static async Task<(string Status, string? HoldReason)> StateAsync(HttpClient c, Guid wo)
    {
        var d = await Ok(await c.GetAsync($"/api/work-orders/{wo}"));
        return (d.GetProperty("status").GetString()!, d.GetProperty("holdReason").ValueKind == JsonValueKind.String ? d.GetProperty("holdReason").GetString() : null);
    }

    private static async Task<bool> NotedAsync(HttpClient c, Guid wo, string note) =>
        (await Ok(await c.GetAsync($"/api/work-orders/{wo}/activity"))).EnumerateArray().Any(a => a.TryGetProperty("body", out var b) && b.GetString() == note);

    private Task<List<OutboundEmail>> MailsAsync(Guid tenant, string key) =>
        DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == tenant && e.EventKey == key).ToListAsync());

    /// <summary>A technician login in <paramref name="language"/>, linked to an employee (no address of its own, so mail goes to the login's); its phone registered when <paramref name="token"/> is given.</summary>
    private async Task<(Guid Employee, Guid User, string Email)> PersonAsync(Loop.Org org, string language, string? token = null)
    {
        var user = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await user.Client.PutAsJsonAsync("/api/auth/me/language", new { language }));
        var emp = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = $"T{Guid.NewGuid():N}"[..8], fullName = "Tech", userId = user.Id, isContractor = false })));
        if (token is not null) await Ok(await user.Client.PostAsJsonAsync("/api/tech/push-token", new { token }));
        return (emp, user.Id, user.Email);
    }

    [SkippableFact]
    public async Task The_sweep_suspends_at_valid_to_and_holds_running_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (running, permit) = await RunningAsync(org);
        // Open work whose permit also ran out: suspended, but there is nothing to hold.
        var waiting = await WorkAsync(org.Admin, org.Site, org.Location);
        await RequireAsync(fx, waiting, "HOT");
        var other = await PermitAsync(fx, waiting, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(5));
        var endsAt = Ago(10);
        await ChangeAsync(permit, p => p.ValidTo = endsAt);
        await ChangeAsync(other, p => p.ValidTo = endsAt);

        var (suspended, notified) = await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant);

        Assert.Equal((2, 0), (suspended, notified));
        var p = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Suspended, endsAt, "Validity ended", "CMX"), (p.Status, p.SuspendedAt, p.SuspendReason, p.SuspendedByName));
        Assert.Equal((1, 1), (p.TimesSuspended, p.TimesExpired));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, running));
        Assert.True(await NotedAsync(org.Admin, running, $"Permit {p.Number} suspended: Validity ended"));
        Assert.Equal(("Open", (string?)null), await StateAsync(org.Admin, waiting));
        // Run again: nothing is left to do.
        Assert.Equal((0, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
    }

    [SkippableFact]
    public async Task The_sweep_suspends_with_email_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (running, permit) = await RunningAsync(org);
        await ChangeAsync(permit, p => { p.ValidTo = Ago(1); p.IssuedById = org.AdminId; p.IssuedByName = "Admin"; });

        Assert.Equal((1, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));

        Assert.Equal(PermitStatus.Suspended, (await ReadAsync(permit)).Status);
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, running));
        Assert.Empty(await MailsAsync(org.Tenant, EmailEvents.PermitSuspended));
    }

    [SkippableFact]
    public async Task A_hold_that_fails_never_stops_the_sweep()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (stuck, first) = await RunningAsync(org);
        var (held, second) = await RunningAsync(org);
        await ChangeAsync(first, p => { p.Number = "PTW-BOOM"; p.ValidTo = Ago(30); p.IssuedById = org.AdminId; p.IssuedByName = "Admin"; });
        await ChangeAsync(second, p => p.ValidTo = Ago(5));

        // The database refuses the hold of the first permit's work (its note names PTW-BOOM), as a save failing for any reason would.
        await using (await FailureInjection.RefuseAsync(fx, "WorkOrderStatusChanges", $"[TenantId] <> '{org.Tenant}' OR [Note] IS NULL OR [Note] NOT LIKE '%PTW-BOOM%'"))
            Assert.Equal((2, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));

        // Both permits are suspended; the work whose hold failed keeps running (the gate refuses its next start), the other is held.
        Assert.Equal([PermitStatus.Suspended, PermitStatus.Suspended], [(await ReadAsync(first)).Status, (await ReadAsync(second)).Status]);
        Assert.Equal(("InProgress", (string?)null), await StateAsync(org.Admin, stuck));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, held));
        var rows = (await MailsAsync(org.Tenant, EmailEvents.PermitSuspended)).Count;
        Assert.Equal(1, rows); // the failed hold still sent its notice, once
        // The next run, without the failure, holds the work that was left running; nothing else changes.
        Assert.Equal((0, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, stuck));
        Assert.True(await NotedAsync(org.Admin, stuck, "Permit PTW-BOOM suspended: Validity ended"));
        var notes = (await Ok(await org.Admin.GetAsync($"/api/work-orders/{stuck}/activity"))).EnumerateArray()
            .Count(a => a.TryGetProperty("body", out var b) && b.GetString() == "Permit PTW-BOOM suspended: Validity ended");
        Assert.Equal(1, notes);
        Assert.Equal((0, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        Assert.Equal(rows, (await MailsAsync(org.Tenant, EmailEvents.PermitSuspended)).Count); // no second notice for the retried hold
    }

    [SkippableFact]
    public async Task Suspension_is_mailed_and_pushed_to_the_right_people()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (adminToken, assigneeToken, holderToken) = ($"tok-{Guid.NewGuid():N}", $"tok-{Guid.NewGuid():N}", $"tok-{Guid.NewGuid():N}");
        await Ok(await org.Admin.PostAsJsonAsync("/api/tech/push-token", new { token = adminToken }));
        var assignee = await PersonAsync(org, "ar", assigneeToken);
        var holder = await PersonAsync(org, "en", holderToken);
        var outsider = await PersonAsync(org, "en"); // on neither the work order nor the permit
        var (_, permit) = await RunningAsync(org, [assignee.Employee]);
        await ChangeAsync(permit, p => { p.ValidTo = Ago(1); p.HolderEmployeeId = holder.Employee; p.HolderName = "Holder"; p.IssuedById = org.AdminId; p.IssuedByName = "Admin"; });

        await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant);

        var mails = await MailsAsync(org.Tenant, EmailEvents.PermitSuspended);
        Assert.Equal(new[] { assignee.Email, holder.Email, org.AdminEmail }.Order(), mails.Select(m => m.ToAddress).Order());
        Assert.DoesNotContain(mails, m => m.ToAddress == outsider.Email);
        Assert.Contains("Permit PTW-00001 suspended", mails.Single(m => m.ToAddress == holder.Email).Subject);
        var arabic = mails.Single(m => m.ToAddress == assignee.Email).Subject;
        Assert.Contains("أُوقف التصريح", arabic);
        Assert.Contains("PTW-00001", arabic);
        Assert.DoesNotContain("suspended", arabic);
        var pushes = await DbAsync(fx, db => db.PushMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.TenantId == org.Tenant && m.EntityType == "Permit").ToListAsync());
        Assert.Equal(new[] { assignee.User, holder.User, org.AdminId }.Order(), pushes.Select(m => m.UserId).Order());
        Assert.Contains("أُوقف التصريح", pushes.Single(m => m.UserId == assignee.User).Title);
        Assert.Equal("Permit PTW-00001 suspended", pushes.Single(m => m.UserId == holder.User).Title);

        // The person who suspended it hears nothing: the same notice, queued by the issuer, reaches the others but not the issuer.
        using (var scope = fx.Factory!.Services.CreateScope())
        {
            var actor = new FixedTenantContext(org.Tenant, org.AdminId, "Admin", "Web");
            await using var scoped = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), actor);
            var p = await scoped.Permits.SingleAsync(x => x.Id == permit);
            await PermitNotices.SuspendedAsync(scoped, actor, scope.ServiceProvider.GetRequiredService<EmailOutbox>(), scope.ServiceProvider.GetRequiredService<PushOutbox>(), p, CancellationToken.None);
            await scoped.SaveChangesAsync();
        }
        var again = await MailsAsync(org.Tenant, EmailEvents.PermitSuspended);
        Assert.Equal((2, 2, 1), (again.Count(m => m.ToAddress == assignee.Email), again.Count(m => m.ToAddress == holder.Email), again.Count(m => m.ToAddress == org.AdminEmail)));
        var morePushes = await DbAsync(fx, db => db.PushMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.TenantId == org.Tenant && m.EntityType == "Permit").ToListAsync());
        Assert.Equal((2, 2, 1), (morePushes.Count(m => m.UserId == assignee.User), morePushes.Count(m => m.UserId == holder.User), morePushes.Count(m => m.UserId == org.AdminId)));
    }

    [SkippableFact]
    public async Task The_ending_notice_goes_once_per_valid_to()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var holder = await PersonAsync(org, "en");
        var (_, permit) = await RunningAsync(org);
        var far = await WorkAsync(org.Admin, org.Site, org.Location);
        await RequireAsync(fx, far, "HOT");
        await PermitAsync(fx, far, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(3)); // not near its end: no notice
        var validTo = DateTimeOffset.UtcNow.AddMinutes(25);
        await ChangeAsync(permit, p => { p.ValidTo = validTo; p.HolderEmployeeId = holder.Employee; p.HolderName = "Holder"; p.IssuedById = org.AdminId; p.IssuedByName = "Admin"; });

        Assert.Equal((0, 1), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        Assert.Equal((0, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        var first = await MailsAsync(org.Tenant, EmailEvents.PermitEnding);
        Assert.Equal(new[] { holder.Email, org.AdminEmail }.Order(), first.Select(m => m.ToAddress).Order());
        Assert.Contains("ends in 30 minutes", first[0].Subject);
        var p = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Issued, validTo), (p.Status, p.EndingNotifiedFor));

        // Issued again for a later end: the new end is announced too.
        var later = DateTimeOffset.UtcNow.AddMinutes(28);
        await ChangeAsync(permit, x => x.ValidTo = later);
        Assert.Equal((0, 1), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        Assert.Equal((0, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        Assert.Equal(4, (await MailsAsync(org.Tenant, EmailEvents.PermitEnding)).Count);
        Assert.Equal(later, (await ReadAsync(permit)).EndingNotifiedFor);
    }

    private static async Task<JsonElement> AlertsAsync(HttpClient c) => await Ok(await c.GetAsync("/api/alerts"));

    private async Task<(HttpClient Client, Guid Id)> RoleUserAsync(HttpClient admin, string[] permissions, Guid[]? sites = null)
    {
        var role = Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = $"Role {Guid.NewGuid():N}"[..20], description = (string?)null, permissions })));
        var email = Addr("permits");
        var user = Id(await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = "Permit person", email, isActive = true, roleIds = new[] { role }, password = Password, siteIds = sites ?? [] })));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return (c, user);
    }

    [SkippableFact]
    public async Task The_bell_counts_permits_waiting_for_me()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var site2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second site", isActive = true })));
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        var issuer = await RoleUserAsync(org.Admin, ["workorders.view", "permits.issue"], [org.Site]);
        var technician = await UserAsync(fx, org.Admin, "Technician");

        async Task<Guid> PermitOnAsync(Guid site, string type, PermitStatus status, Guid? requestedBy = null)
        {
            var wo = await WorkAsync(org.Admin, site);
            var permit = await PermitAsync(fx, wo, type, status);
            if (requestedBy is not null) await ChangeAsync(permit, p => p.RequestedById = requestedBy);
            return permit;
        }
        await PermitOnAsync(org.Site, "HOT", PermitStatus.Requested);                      // needs approval: the approver's, not the issuer's
        await PermitOnAsync(org.Site, "ELEC", PermitStatus.Requested, approver.Id);       // the approver asked for it themselves
        await PermitOnAsync(org.Site, "HGT", PermitStatus.Requested);                     // needs no approval: the issuer's
        await PermitOnAsync(org.Site, "EXC", PermitStatus.Approved);                      // the issuer's
        await PermitOnAsync(org.Site, "CSE", PermitStatus.Issued);                        // nobody's waiting
        await PermitOnAsync(org.Site, "HOT", PermitStatus.Closed);
        await PermitOnAsync(site2, "ELEC", PermitStatus.Approved);                        // another site

        int? Count(JsonElement a) => a.GetProperty("permitsWaitingForMe").ValueKind == JsonValueKind.Null ? null : a.GetProperty("permitsWaitingForMe").GetInt32();
        Assert.Equal(1, Count(await AlertsAsync(approver.Client)));       // HOT by someone else; not their own ELEC; not HGT
        Assert.Equal(2, Count(await AlertsAsync(issuer.Client)));         // HGT and the approved EXC; not the other site's
        Assert.Equal(5, Count(await AlertsAsync(org.Admin)));             // both roles on every site: HOT, ELEC, HGT, EXC and the other site's ELEC
        Assert.Null(Count(await AlertsAsync(technician.Client)));
    }

    [SkippableFact]
    public async Task A_suspension_that_fails_never_stops_the_sweep()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (stuck, first) = await RunningAsync(org);
        var (held, second) = await RunningAsync(org);
        await ChangeAsync(first, p => { p.Number = "PTW-BOOM"; p.ValidTo = Ago(30); });
        await ChangeAsync(second, p => p.ValidTo = Ago(5));

        // The database refuses to suspend the first permit, as a save failing for any reason would: it is skipped and the second is still suspended.
        await using (await FailureInjection.RefuseAsync(fx, "Permits", $"[TenantId] <> '{org.Tenant}' OR [Number] <> 'PTW-BOOM' OR [Status] <> {(int)PermitStatus.Suspended}"))
            Assert.Equal((1, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));

        Assert.Equal([PermitStatus.Issued, PermitStatus.Suspended], [(await ReadAsync(first)).Status, (await ReadAsync(second)).Status]);
        Assert.Equal(("InProgress", (string?)null), await StateAsync(org.Admin, stuck));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, held));
        // The next run suspends it and holds its work.
        Assert.Equal((1, 0), await Sweep.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant));
        Assert.Equal(PermitStatus.Suspended, (await ReadAsync(first)).Status);
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, stuck));
    }
}
