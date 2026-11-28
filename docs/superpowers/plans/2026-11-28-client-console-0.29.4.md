# CMX 0.29.4 Client Console Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** CWorks staff run the subscription business from inside CMX: create client organizations with per-type user limits and dates, see usage, and let the subscription cycle (reminders → read-only → suspended → due for deletion) run itself; clients join by invitation and can reset passwords.

**Architecture:** Plan and state fields on `Tenant`; a pure `SubscriptionRules` decides each organization's state and a `Subscriptions` service applies the effects (sessions, jobs, logs). A middleware refuses changes while read-only. Operators are separate records with their own cookie scheme on `/api/operator`, password + TOTP. The console is a separate route tree (`/operator`) in the same React app. Whole-organization delete and export reuse one model-driven table discovery extracted from `PendingSignUps`.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, xUnit + `SkippableFact` against SQL, React 19 + Mantine 8 + react-query, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-28-client-console-0.29.4-design.md` (approved 28 Nov 2026). Read it before any task.

**Execution:** subagent-driven (chosen by the owner on 28 Nov 2026), as for earlier releases.

## Global Constraints

- Start only after 0.29.3 is merged to `main`: `git rebase main` on `feature/console-0.29.4` first (Task 0). Console screens use 0.29.3's tokens and shared components as they land on `main` (see 0.29.3's CHANGELOG entry and `web/src/theme.ts`).
- Exact numbers: reminders **30, 14 and 7** days before Ends on; read-only **14** days from Ends on; due for deletion **90** days after suspension; export download **7** days; delete needs an export completed in the last **30** days or "Delete without an export" + reason; invite link **7 days**; reset link **1 hour**; operator setup link **24 hours**; operator session **8 hours**, idle timeout **30 minutes**; **10** recovery codes shown once; TOTP **RFC 6238, 6 digits, SHA-1, 30 s**.
- Requester set = `{requests.create, locations.view, assets.view}`. Technician set = the default Technician role's permissions ∪ the default Viewer role's (from `TenantProvisioning.DefaultRoles`). Anything beyond = office user. Inactive and anonymised people, service accounts don't count; invited people do.
- Exact client-facing copy (spec): "Your plan includes 5 office users. Ask CWorks to add more." · banner "Your CMX subscription ended on 1 Mar. You can view and export your data until 15 Mar. Contact CWorks to renew." · suspended sign-in "This organization's CMX subscription has ended. Contact CWorks." · Settings › Users line "4 of 5 office users · 12 of 15 technicians · 31 requesters".
- Every new client-facing server text has an entry in `server/FourC.Cmms.Api/Localization/ar.json` (templates with `{0}` where numbers vary); every new web key has `en.json` + `ar.json` entries (`locales.test.ts` enforces). The console (`web/src/operator`) is English only: plain strings, no `t()`.
- Existing organizations after the migration: Kind Paid, no limits, no dates, State Active. Nothing changes for them.
- Limits stop **adding** people; they never deactivate anyone.
- The console never returns client records: only counts, dates, settings, and administrators' names and e-mails.
- No e-mail address or IP address in any log line (ids only), as in 0.29.0.
- Public sign-up off by default (`Auth:AllowRegistration` default `false` everywhere it is read).
- One EF migration for the release (`ClientConsole`, Task 1). Later tasks don't add migrations; if one needs a column, amend Task 1's migration and say so in the report.
- Tests first for every behaviour. Server: `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/console-0.29.4 /Users/mohamedfahmy/Projects/cmx-helpers/cmx-test "FullyQualifiedName~<Class>"`. Web: `WT=… cmx-web <pattern>`. Migration: `WT=… cmx-ef ClientConsole`.
- Test classes follow `PendingSignUpTests`: `public class XTests(ApiFixture fx) : IClassFixture<ApiFixture>`, `[SkippableFact]`, `Skip.IfNot(fx.Enabled, …)`, helpers from `Loop` (`OrgAsync`, `UserAsync`, `DbAsync`, `Ok`, `Bad`, `Id`, `Addr`).

## Review Focus

1. A suspended organization's person types the **right** password → 403 `subscription-ended` with the spec message; a **wrong** password → the usual "Invalid email or password." (no hint the organization exists). Test in Task 4.
2. A phone holding queued changes while the organization is read-only → the changes stay `waiting` (not `failed`), the loop stops, and they send after renewal. Test in Task 12.
3. A role edit that only adds permissions inside the technician set (`reports.view`, `purchasing.view`) keeps its people technicians; adding `workorders.edit` moves them to office and is refused when that exceeds the limit. Test in Task 2.
4. Extending Ends on for a **manually** suspended organization does not reactivate it. Test in Task 3.
5. Day boundaries use the organization's time zone: at 23:30 UTC on 28 Feb, an organization in `Africa/Cairo` with Ends on 1 Mar is already read-only. Test in Task 3.

## File map

| Area | Files |
|---|---|
| Model | `server/FourC.Cmms.Core/Tenancy/Tenant.cs` (plan fields), `Tenancy/Subscription.cs` (new: enums, `TenantQueries`), `Platform/Operators.cs` (new: `Operator`, `OperatorSession`, `OperatorLogEntry`, `ClientDeletion`), `Platform/UsageDay.cs`, `Platform/OrganizationExport.cs`, `Identity/PasswordLink.cs`, `Identity/Identity.cs` (`AppUser.InvitedAt`), `Data/CmmsDbContext.cs`, one migration |
| Server features | `Features/Seats.cs`; `Features/Subscriptions/{SubscriptionRules,Subscriptions,SubscriptionGate,SubscriptionReminders}.cs`; `Features/PasswordLinks.cs`; `Features/OrganizationEraser.cs`; `Features/OrganizationExports.cs`; `Features/Console/{Totp,OperatorAuth,OperatorBootstrap,NetworkAllowList,OperatorLog,ClientUsage,ConsoleClientEndpoints,ConsoleOperatorEndpoints}.cs`; edits to `AuthEndpoints`, `AdminEndpoints`, `PendingSignUps`, `PmGenerator`, `PlatformJobs`, `EmailOutbox`, `EmailTemplates`, `EmailSenderService`, `OverdueNotifier`, `ContractNotifier`, `Import/ImportWorker`, `Program.cs`, `TenantProvisioning` |
| Web (client) | `web/src/pages/PasswordPages.tsx` (+test), `components/SubscriptionBanner.tsx`, `subscription.ts` (+test), `pages/settings/SettingsPage.tsx` (users), `pages/settings/seats.ts` (+test), `pages/settings/DataExportSettings.tsx`, `tech/api.ts`, `tech/outbox.ts` (+test), `App.tsx`, `pages/AuthPages.tsx`, locales |
| Web (console) | `web/src/operator/*` |
| Infra/docs | `infra/aws/cmms.yml`, `.github/workflows/deploy-aws.yml`, `.github/workflows/ci.yml` (shellcheck list), `deploy/aws/dr-purge-org.sh`, `docs/CLIENT_CONSOLE.md`, `docs/SECURITY_AND_BACKUPS.md`, `CHANGELOG.md` |

---

### Task 0: Rebase onto 0.29.3

- [ ] **Step 1:** Confirm `main` contains the 0.29.3 release commit (`git log main --oneline | grep -m1 "0.29.3"`). If it doesn't, stop: the build waits for it.
- [ ] **Step 2:** `git rebase main` on `feature/console-0.29.4` (only the design and plan docs are on it). Run the full server and web suites once for a clean baseline; record the counts in the ledger.

### Task 1: Data model and the one migration

**Files:** Modify `Tenancy/Tenant.cs`, `Identity/Identity.cs`, `Data/CmmsDbContext.cs`; Create `Tenancy/Subscription.cs`, `Platform/Operators.cs`, `Platform/UsageDay.cs`, `Platform/OrganizationExport.cs`, `Identity/PasswordLink.cs`, `Features/Console/OperatorLog.cs`, migration `ClientConsole`; Test `server/FourC.Cmms.Tests/ConsoleModelTests.cs`.

**Interfaces — Produces:**
- `enum PlanKind { Trial = 1, Paid = 2, Internal = 3 }`; `enum SubscriptionState { Active = 1, EndingSoon = 2, ReadOnly = 3, Suspended = 4, DueForDeletion = 5 }` (order matters: `< ReadOnly` = accepts changes, `< Suspended` = can sign in).
- `Tenant`: `PlanKind Kind = Paid`, `int? OfficeUserLimit`, `int? TechnicianLimit`, `DateOnly? StartsOn`, `DateOnly? EndsOn`, `string? PlanNotes` (max 2000), `SubscriptionState State = Active`, `DateTimeOffset? StateChangedAt`, `bool SuspendedManually`, `DateOnly? SuspendedOn`, `int? ReminderSent` (last reminder threshold e-mailed for the current Ends on).
- `TenantQueries.Writable(this IQueryable<Tenant>)` = `IsActive && State < ReadOnly`.
- `AppUser.InvitedAt` (`DateTimeOffset?`).
- `PasswordLink : Entity, ITenantOwned` {`TenantId`, `UserId`, `PasswordLinkPurpose Purpose` (`Invite = 1, Reset = 2`), `TokenHash` (64), `CreatedAt`, `ExpiresAt`, `UsedAt?`}; index on `TokenHash`.
- `UsageDay : Entity, ITenantOwned` {`TenantId`, `DateOnly Day`, `int OfficeUsers`, `int Technicians`, `int Requesters`, `int ActivePeople30`, `long StorageBytes`, `int WorkOrders30`, `int AiActionsMonth`, `decimal AiCostMonth`, `int Devices`}; unique (`TenantId`, `Day`).
- `OrganizationExport : Entity, ITenantOwned` {`TenantId`, `RequestedAt`, `RequestedBy` (200), `ExportStatus Status` (`Queued = 1, Running = 2, Ready = 3, Failed = 4, Expired = 5`), `StorageKey?`, `long? Size`, `ReadyAt?`, `ExpiresAt?`, `DownloadedAt?`, `Error?` (500)}.
- `Operator : Entity` {`Email`, `NormalizedEmail` (unique), `FullName`, `OperatorRole Role` (`Owner = 1, Support = 2`), `PasswordHash?`, `ProtectedTotpSecret?`, `TotpConfirmedAt?`, `long? LastTotpStep`, `List<string> RecoveryCodeHashes` (JSON), `SetupTokenHash?`, `SetupTokenExpires?`, `int FailedAttempts`, `LockedUntil?`, `bool IsActive = true`, `CreatedAt`, `LastSignInAt?`}.
- `OperatorSession : Entity` {`OperatorId`, `CreatedAt`, `LastSeenAt`, `ExpiresAt`, `RevokedAt?`}.
- `OperatorLogEntry : Entity` {`At`, `Guid? OperatorId`, `OperatorName` (200), `Action` (100), `Guid? ClientId`, `ClientName?`, `Changes?` (JSON text), `Reason?` (500)}; index (`ClientId`, `At`).
- `ClientDeletion : Entity` {`ClientId`, `ClientName`, `Slug`, `ClientCreatedAt`, `DeletedAt`, `DeletedBy`, `Counts` (JSON text), `Guid? ExportId`, `SkippedExportReason?`, `DateOnly DatabaseCopiesGoneBy`, `DateOnly LondonFileVersionsGoneBy`, `int FilesNotDeleted`, `IrelandPurgedAt?`, `IrelandPurgedBy?`}.
- None of `Operator`, `OperatorSession`, `OperatorLogEntry`, `ClientDeletion` has a property named `TenantId` or a foreign key to an organization's table (they must survive the organization).
- `OperatorLog.Add(CmmsDbContext db, string operatorName, Guid? operatorId, string action, Guid? clientId, string? clientName, object? changes = null, string? reason = null)`: adds an entry (saved by the caller).

- [ ] **Step 1: Write the failing tests** in `ConsoleModelTests`:
  - `Existing_organizations_start_paid_unlimited_and_active`: `OrgAsync`, read the tenant → `Kind == Paid`, both limits null, `StartsOn`/`EndsOn` null, `State == Active`, `IsActive`.
  - `Console_records_have_no_organization_id`: for each of the four platform types, `typeof(T).GetProperty("TenantId") is null`, and the EF model has no foreign key from them.
  - `New_tables_round_trip`: save and read back one row of each new entity (tenant-owned ones through a tenant-bound context).
- [ ] **Step 2:** Run → FAIL (types missing).
- [ ] **Step 3:** Add the types and `DbSet`s, configure lengths/indexes/JSON for `RecoveryCodeHashes`, then `cmx-ef ClientConsole`. Read the generated migration: new `Tenants` columns get defaults `Kind = 2`, `State = 1`, `SuspendedManually = 0`; nothing else touched.
- [ ] **Step 4:** Run `ConsoleModelTests` and `PendingSignUpTests` → PASS (the removal discovers the new tenant-owned tables by itself).
- [ ] **Step 5:** Commit `feat(0.29.4): plan, subscription and console tables`.

### Task 2: User types and limits (seats)

**Files:** Create `Features/Seats.cs`; Modify `Features/AdminEndpoints.cs`; `Localization/ar.json`; Test `SeatTests.cs`.

**Interfaces — Produces:**
- `enum UserType { Requester = 1, Technician = 2, Office = 3 }`; `record SeatCounts(int Office, int Technicians, int Requesters)`.
- `Seats.RequesterPermissions`, `Seats.TechnicianPermissions` (`IReadOnlySet<string>`, built from `TenantProvisioning.DefaultRoles`).
- `Seats.Classify(IEnumerable<string> permissions) -> UserType` (no permissions → Requester).
- `Seats.CountAsync(CmmsDbContext db, CancellationToken ct) -> Task<SeatCounts>` (tenant-bound context).
- `Seats.PersonProblemAsync(CmmsDbContext db, Guid? userId, bool active, IReadOnlyCollection<Guid> roleIds, CancellationToken ct) -> Task<string?>` and `Seats.RoleProblemAsync(CmmsDbContext db, Guid roleId, IReadOnlyCollection<string> permissions, CancellationToken ct) -> Task<string?>`: count before and after the change (in memory); return a message only when a type's count **rises** and ends above its limit.
- `GET /api/users/seats` (UsersManage) → `{ office, officeLimit, technicians, technicianLimit, requesters }`.
- Copy: "Your plan includes {0} office users. Ask CWorks to add more." / "Your plan includes 1 office user. Ask CWorks to add more." (same pair for technicians); role edit: "This change would make {0} more people office users, and your plan includes {1}. Ask CWorks to add more." (and technicians). Arabic for all.

- [ ] **Step 1: Write the failing tests** (`SeatTests`):
  - `Classify_follows_the_permission_sets`: Requester role perms → Requester; Technician → Technician; Viewer → Technician; Technician + `reports.view` → Technician; Technician + `workorders.edit` → Office; empty → Requester.
  - `Adding_a_person_over_the_office_limit_is_refused`: set `OfficeUserLimit = 1` (the admin), POST `/api/users` with Maintenance Manager → 400, title `"Your plan includes 1 office user. Ask CWorks to add more."`; a Requester is still added (free).
  - `Reactivating_or_promoting_over_the_limit_is_refused`: `TechnicianLimit = 1`, one technician active, a second inactive → PUT making it active → 400; demoting the office admin's second user to Technician when technicians are full → 400.
  - `Lowering_a_limit_cuts_nobody_off`: 2 technicians, set limit 1 → both still sign in; adding a third → 400; demoting one to Requester → OK.
  - `Role_edits_count_their_people` (Review Focus 3): 3 technicians on a custom role, `OfficeUserLimit = 1`; PUT role adding `reports.view` → 200; adding `workorders.edit` → 400 with "This change would make 3 more people office users, and your plan includes 1. Ask CWorks to add more."
  - `Service_accounts_and_anonymised_people_dont_count`; `Seats_endpoint_reports_counts_and_limits`.
  - `Limit_messages_have_Arabic`: same refusal with `Accept-Language: ar` → title differs from the English and contains "1".
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement `Seats`; call `PersonProblemAsync` in POST and PUT `/users` (after validation, before saving) and `RoleProblemAsync` in PUT `/roles/{id}`; throw `DomainException(message)` on a problem. Add `/users/seats`. Add the Arabic templates.
- [ ] **Step 4:** Run `SeatTests` + `ApiTests` → PASS.
- [ ] **Step 5:** Commit `feat(0.29.4): per-type user limits`.

### Task 3: Subscription state machine

**Files:** Create `Features/Subscriptions/SubscriptionRules.cs`, `Features/Subscriptions/Subscriptions.cs`; Modify `Features/PlatformJobs.cs`, `PmGenerator.cs` (scheduler tenant list), `OverdueNotifier.cs`, `ContractNotifier.cs`, `Import/ImportWorker.cs`; Test `SubscriptionRulesTests.cs` (pure), `SubscriptionCycleTests.cs`.

**Interfaces — Produces:**
- `SubscriptionRules` constants `EndingSoonDays = 30`, `ReadOnlyDays = 14`, `DeletionAfterDays = 90`, `ReminderDays = [30, 14, 7]`.
- `SubscriptionRules.Today(string timeZone, DateTimeOffset now) -> DateOnly` (uses `Sla.Zone`).
- `SubscriptionRules.Target(PlanKind kind, DateOnly? endsOn, bool suspendedManually, DateOnly? suspendedOn, DateOnly today) -> SubscriptionState`:
  manual → Suspended, or DueForDeletion once `today ≥ suspendedOn + 90`; Internal or no Ends on → Active; `endsOn − today > 30` → Active; `1..30` → EndingSoon; `endsOn ≤ today < endsOn + 14` → ReadOnly; from `endsOn + 14` → Suspended; from `endsOn + 14 + 90` → DueForDeletion.
- `SubscriptionRules.SuspendedOn(DateOnly endsOn) => endsOn + 14`; `ReadOnlyUntil(DateOnly? endsOn)`; `DeletionDueOn(DateOnly? suspendedOn)`.
- `SubscriptionRules.ReminderDue(PlanKind kind, DateOnly? endsOn, int? reminderSent, DateOnly today) -> int?`: null for Internal/no end/`days ≤ 0`; else the smallest of 7/14/30 that is ≥ days; null when `reminderSent` is already ≤ it.
- `Subscriptions.ApplyAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, string actorName, Guid? actorId, CancellationToken ct) -> Task<SubscriptionState>`: recompute and, on change, set `State`, `StateChangedAt`, `IsActive = State < Suspended`, `SuspendedOn` (date-driven: `endsOn + 14`); entering Suspended/DueForDeletion from below revokes every session of the organization (`Sessions.RevokeAsync`); returning to Active/EndingSoon from ReadOnly or above calls `PmGenerator.SkipMissedAsync` (Task 6; a no-op stub until then); writes a client activity entry (`AuditLog.Event(db, "Tenant", id, "SubscriptionStateChanged", {state: {from, to}})`, from a context with `FixedTenantContext(tenantId, null, "CWorks", "CWorks")`) and an `OperatorLog` entry; calls `SubscriptionGate.Invalidate` (Task 4; add the static now with an empty body if Task 4 isn't in yet).
- `Subscriptions.RunAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)`: every organization except pending sign-ups; one that fails is logged by id and the rest continue.
- `PlatformJobs`: run `Subscriptions.RunAsync` on **every hourly tick** (call: so a day starts on time in every time zone; it is idempotent). Its job runner passes the scope's `IServiceProvider` to jobs that need services.
- PM scheduler, `OverdueNotifier`, `ContractNotifier` and `ImportWorker` pick organizations with `.Writable()` instead of `IsActive` (an import queued before read-only waits until renewal). Contract renewal already catches up several periods in one pass, which matches "runs once"; no change beyond the filter.

- [ ] **Step 1: Write the failing tests.** `SubscriptionRulesTests` (pure, `[Fact]`), table of `(kind, endsOn, manual, suspendedOn, today) → state` covering each boundary: 31 days → Active, 30 → EndingSoon, 1 → EndingSoon, 0 → ReadOnly, −13 → ReadOnly, −14 → Suspended, −104 → DueForDeletion, Internal at −200 → Active, no end → Active, manual with dates in the future → Suspended, manual + 90 days → DueForDeletion. `Reminders_fire_once_per_threshold`: days 31 → null; 30 → 30; 30 with sent 30 → null; 13 with sent 30 → 14; 10 with nothing sent → 14; 7 with sent 14 → 7; 0 → null; Internal → null. `Today_uses_the_time_zone` (Review Focus 5): `Today("Africa/Cairo", 2027-02-28T23:30Z) == 2027-03-01`, and `Target` with Ends on 2027-03-01 is ReadOnly.
  `SubscriptionCycleTests` (SQL): `Ending_dates_move_an_organization_along` (set Ends on in the past by 20 days, run → Suspended, `IsActive` false, the admin's cookie gets 401 with `X-Session-Revoked`, API key refused); `Manual_suspension_holds_when_dates_move` (Review Focus 4: `SuspendedManually = true`, Ends on +1 year, run → still Suspended); `Internal_never_moves`; `Read_only_pauses_change_jobs` (read-only org with a due PM schedule: PM scheduler run creates nothing; an active org's schedule still generates); `State_changes_are_logged_for_the_client_and_CWorks`.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement rules, service, the hourly call and the `.Writable()` filters.
- [ ] **Step 4:** Run both test classes plus `PlatformJobTests`, `ContractTests`, `OverdueTests` (whatever exists for those jobs) → PASS.
- [ ] **Step 5:** Commit `feat(0.29.4): subscription cycle`.

### Task 4: Read-only gate, subscription info and suspended sign-in

**Files:** Create `Features/Subscriptions/SubscriptionGate.cs`; Modify `Program.cs`, `Features/AuthEndpoints.cs`, `ar.json`; Test `SubscriptionGateTests.cs`.

**Interfaces — Produces:**
- `SubscriptionGate.UseSubscriptionGate(this IApplicationBuilder)` — registered right after `UseApiKeyRules()`. For a request whose principal carries a tenant (cookie or key): looks up `(State, EndsOn)` through `IMemoryCache` (30 s, key `subscription:{tenantId}`); when ReadOnly and the method isn't GET/HEAD/OPTIONS and the path isn't allowed → **423** `{ title, status: 423, code: "subscription-read-only" }` with header `X-Subscription: read-only`. Allowed: `/api/auth/*`, `/api/organization-exports/*`, `/api/devices/*`, `/api/users/{id}/devices/*`.
- `SubscriptionGate.Invalidate(IMemoryCache cache, Guid tenantId)`.
- Refusal copy (call): "Your CMX subscription has ended, so nothing can be changed. You can still view and export your data."
- `GET /api/auth/me` adds `subscription: { state, endsOn, readOnlyUntil }`.
- `/auth/login` and `/auth/renew-password`: person exists and is active, organization `State ≥ Suspended` → check the password as usual (counted by the guard); right → 403 `{ title: "This organization's CMX subscription has ended. Contact CWorks.", code: "subscription-ended" }`; wrong → the usual 401.

- [ ] **Step 1: Write the failing tests:** `Read_only_refuses_changes_but_allows_reading` (PUT an asset → 423 with code and header; GET assets → 200; sign out → 200; `/api/auth/change-password` → allowed); `Read_only_applies_to_api_keys_too`; `Me_reports_the_subscription` (ReadOnly with Ends on 2027-03-01 → `readOnlyUntil` 2027-03-15); `Suspended_sign_in_says_why_only_with_the_right_password` (Review Focus 1); `Refusal_has_Arabic`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement. **Step 4:** Run + `AuthTests`/`ApiKeyTests` → PASS. **Step 5:** Commit `feat(0.29.4): read-only gate and suspended sign-in`.

### Task 5: Reminder e-mails and platform e-mails

**Files:** Create `Features/Subscriptions/SubscriptionReminders.cs`; Modify `EmailOutbox.cs`, `EmailTemplates.cs`, `EmailSenderService.cs`, `Data/CmmsDbContext.cs` (save guard), `Subscriptions.RunAsync`, `ar.json`; Test `SubscriptionReminderTests.cs`.

**Interfaces — Produces:**
- `EmailOutbox.QueuePlatformAsync(CmmsDbContext db, string eventKey, string toAddress, string? toName, EmailContent content, CancellationToken ct)`: an `OutboundEmail` with `TenantId = Guid.Empty`, from a context bound to no organization. The `SaveChangesAsync` guard keeps `Guid.Empty` for an added `OutboundEmail` when the context has no organization (it still stamps in a bound context and still throws for any other entity). The sender treats `Guid.Empty` as from-name "CMX".
- `SubscriptionReminders.SendAsync(IServiceProvider sp, Tenant t, int threshold, DateOnly today, CancellationToken ct)`: system e-mail `subscription.reminder` to active people with `settings.manage` (each in their language), plus `Operator:NotifyEmail` (English, platform e-mail) when set; then `ReminderSent = threshold`. Called from `Subscriptions.RunAsync` when `ReminderDue` returns a value.
- Plan edits that change Ends on reset `ReminderSent` to null (Task 9 calls this; put the rule in one helper `Subscriptions.EndsOnChanged(Tenant t)`).
- Template copy (call): subject "Your CMX subscription ends on {date}", heading "Your CMX subscription ends in {n} days", body "After that date you can view and export your data for 14 days, then nobody can sign in. Contact CWorks to renew." (Arabic too); the operator copy names the organization.

- [ ] **Step 1: Write the failing tests:** `Reminders_go_to_settings_managers_once` (Ends on today+30 → run twice → one e-mail per admin, none to a technician; Arabic admin gets Arabic subject); `Operators_get_a_copy` (`Operator:NotifyEmail` set in a fixture subclass → one platform e-mail, from-name CMX after `EmailSenderService.RunOnceAsync`); `Bound_contexts_still_stamp_their_organization` (an `OutboundEmail` added in a bound context gets that tenant); `Internal_orgs_get_no_reminders`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS (+ `EmailTests`). **Step 5:** Commit `feat(0.29.4): subscription reminders`.

### Task 6: PM schedules restart from today after a pause

**Files:** Modify `Features/PmGenerator.cs`, `Subscriptions.cs`; Test `PmResumeTests.cs`.

**Interfaces — Produces:** `PmGenerator.SkipMissedAsync(CmmsDbContext db, DateOnly today, CancellationToken ct) -> Task<IReadOnlyList<(Guid ScheduleId, string Code, int Skipped)>>` (tenant-bound context): for each active **Scheduled-basis** schedule with `NextDueDate < today`, advance exactly as the generator's skip branch does (`AdvanceSpread(s, countPeriod: false)` for spread schedules, else `PmTriggers.Next(s, due, calendars)`; set `LastDueDate`), at most 2000 steps per schedule; save; write `AuditLog.Event(db, "PmSchedule", id, "MissedOccurrencesSkipped", { skipped: { to: n } })` for each with `n > 0`. Meter and Actual-basis schedules are untouched.

- [ ] **Step 1: Write the failing tests:** `Missed_occurrences_are_skipped_not_generated` (monthly schedule due 5 months ago; `SkipMissedAsync` → `NextDueDate ≥ today`, 5 skipped, no work orders created; then a scheduler run creates at most one for today's occurrence if it is due); `Spread_schedules_move_their_block_on`; `Return_to_active_runs_it` (read-only org renewed through `Subscriptions.ApplyAsync` → the skip entry is in the client's activity log).
- [ ] **Step 2–4:** FAIL → implement (replace Task 3's stub) → PASS with `PmTests`. **Step 5:** Commit `feat(0.29.4): PM restarts from today after a pause`.

### Task 7: Invitations, forgot password, closed sign-up

**Files:** Create `Features/PasswordLinks.cs`; Modify `AuthEndpoints.cs`, `AdminEndpoints.cs`, `EmailOutbox.cs`, `EmailTemplates.cs`, `TenantProvisioning.cs` (`adminPassword` may be null → no hash, `InvitedAt = now`, no password-history row), `Infrastructure/AbuseLimits.cs` (`Reset` policy, `Abuse:ResetsPerHour`, 10/hour per address), `Program.cs`, `ar.json`, `Tests/ApiTests.cs` (fixture: `b.UseSetting("Auth:AllowRegistration", "true")` before `Configure(b)`, with a comment: sign-up is closed by default since 0.29.4 and tests create organizations through it); Test `PasswordLinkTests.cs`.

**Interfaces — Produces:**
- `PasswordLinks.InviteLife = 7 days`, `ResetLife = 1 hour`; `IssueAsync(CmmsDbContext db, AppUser user, PasswordLinkPurpose purpose, DateTimeOffset now, CancellationToken ct) -> Task<string>` (raw token; earlier unused links of that person are marked used; hash with `SignUpConfirmation.Hash`/`NewToken`); `FindAsync(CmmsDbContext db, string token, DateTimeOffset now) -> Task<PasswordLink?>` (unused, unexpired).
- `EmailOutbox.InvitationAsync(CmmsDbContext db, Tenant t, AppUser user, string token, CancellationToken ct)` and `PasswordResetAsync(...)`: system e-mails, person's language or the organization's, link `/set-password?token=…`.
- `UserInput` gains `bool Invite = false`. POST `/users` with `Invite` → no password allowed, user saved with `InvitedAt`, link + e-mail; neither password nor invite → "Set an initial password or send an invitation."
- `POST /api/users/{id}/invite` (UsersManage) → Invite purpose if the person has no password, else Reset; `{ purpose }`. `GET /users` rows add `invited` (no password, not a service account, not anonymised).
- `POST /api/auth/forgot-password { email }` → always `{ ok: true }`; sends a Reset link (or an Invite link to someone who never set a password) only to an active person of an organization with `State < Suspended` that isn't a pending sign-up; activity `PasswordResetRequested` on the person; rate limit `Reset`.
- `POST /api/auth/password-link { token }` → `{ purpose, fullName, email, organization, minLength }` or 400 "This link has expired or was already used."
- `POST /api/auth/set-password { token, password }` → password validators + `PasswordRules.ProblemsAsync` (field `password`); sets the hash, `PasswordRules.RecordAsync`, new security stamp, clears lockout, marks links used, revokes every session of the person, activity `PasswordSet` (invite) / `PasswordReset`; `{ email }`. Rate limit `Confirm`.
- `Auth:AllowRegistration` defaults to `false` in `AuthEndpoints.AllowRegistration` and `EmailOutbox.AllowedFor`.
- Copy (call): invitation subject "You're invited to CMX", heading "Set your password to start using CMX", body "Select the button to choose your password. The link works for 7 days and once only.", button "Set your password"; reset subject "Reset your CMX password", heading "Choose a new password", body "Select the button to choose a new password. The link works for 1 hour and once only. If you didn't ask for this, you can ignore this e-mail; your password stays the same.", button "Choose a new password". Arabic for all.

- [ ] **Step 1: Write the failing tests:** `Invited_people_set_a_password_and_sign_in` (invite → e-mail row with link → password-link shows purpose Invite → set-password → login OK; link reused → 400); `Invites_count_against_limits` (technician limit full → inviting a technician → 400); `Links_expire` (invite at now−8 days → 400; reset at now−61 minutes → 400); `Forgot_password_never_says_who_exists` (unknown address and known address both `{ok:true}`; only the known one queues an e-mail; a suspended org's person gets none; a service account gets none); `Setting_a_password_signs_out_other_devices`; `Resend_to_someone_with_a_password_is_a_reset`; `Sign_up_is_closed_by_default` (fixture subclass without the setting → `/auth/options` false, `/auth/register` 403); `Password_emails_have_Arabic`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS + full `SignUpConfirmationTests`, `PendingSignUpTests`, `AuthTests`. **Step 5:** Commit `feat(0.29.4): invitations and forgot password; sign-up closed by default`.

### Task 8: Operator accounts and sign-in

**Files:** Create `Features/Console/Totp.cs`, `OperatorAuth.cs`, `OperatorBootstrap.cs`, `NetworkAllowList.cs`, `ConsoleOperatorEndpoints.cs`; Modify `Program.cs`, `EmailTemplates.cs`; Test `TotpTests.cs` (pure), `OperatorAuthTests.cs`.

**Interfaces — Produces:**
- `Totp.Compute(byte[] secret, long unixSeconds) -> string`; `Totp.Verify(byte[] secret, string code, DateTimeOffset now, long? lastStep, out long step) -> bool` (±1 step, refuses `step ≤ lastStep`); `Totp.NewSecret() -> byte[]` (20 bytes); `Base32.Encode(byte[])`; `Totp.Uri(string email, byte[] secret)` = `otpauth://totp/CMX%20Console:{email}?secret=…&issuer=CMX%20Console&digits=6&period=30`.
- Recovery codes: 10, format `XXXX-XXXX` from `ABCDEFGHJKMNPQRSTVWXYZ23456789`, stored as SHA-256 of the code upper-cased without the dash; one use each.
- Schemes: `OperatorAuth.Scheme = "Operator"` (cookie `cmx.op`, path `/api/operator`, HttpOnly, SameSite Strict, secure as the app cookie) and `OperatorAuth.PendingScheme = "OperatorPending"` (cookie `cmx.op.pending`, path `/api/operator/auth`, 5 minutes, carries the operator id after the password). Principal claims `op_id`, `op_sid`, `op_role`. Policies `"Operator"` and `"OperatorOwner"`. Each request validates the `OperatorSession`: refused when revoked, past `ExpiresAt` (8 h from sign-in) or idle > 30 min; touches `LastSeenAt` at most once a minute.
- Lockout: 5 wrong passwords or codes in a row → `LockedUntil = now + 15 min`; the address guard (`SignInGuard`) counts operator failures too. Log lines carry the operator id only.
- TOTP secret stored with `IDataProtector` purpose `"Operator.Totp"`.
- Endpoints under `/api/operator/auth`: `POST /sign-in {email,password}` → `{ next: "code" }` (pending cookie) or 401 "Invalid email or password."; `POST /code { code? , recoveryCode? }` → full session, `{ ok, recoveryCodesLeft }`; `POST /setup/check {token}` → `{ email, fullName }`; `POST /setup {token,password}` → `{ secret (base32), uri }`; `POST /setup/confirm {token, code}` → `{ recoveryCodes: string[10] }` and clears the token; `POST /sign-out`; `GET /me` → `{ id, fullName, email, role }`.
- `/api/operator/operators` (Owner): `GET`, `POST {email, fullName, role}` (setup link 24 h, platform e-mail "Set up your CMX console sign-in"), `PUT /{id} {role, isActive}` (can't demote or deactivate yourself or the last active owner), `POST /{id}/resend-setup`. Every change → `OperatorLog`.
- `OperatorBootstrap.RunAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)` at start-up after migrations: does nothing if any operator has `TotpConfirmedAt`; with `Operator:BootstrapEmail` set and no operator → creates an Owner with a 24 h setup link and e-mails it; when only an unfinished operator with that address exists and its link has expired → a fresh link (call: so a missed first e-mail isn't a dead end). Logs `OperatorBootstrapSent {OperatorId}`.
- `NetworkAllowList`: `Operator:AllowedNetworks` (comma-separated CIDRs, IPv4/IPv6); when set, `/api/operator/*` from other addresses (`VisitorAddress.Of`) answers 404.
- A client cookie never authenticates `/api/operator`, and the operator cookie never authenticates client endpoints (different schemes; the Smart policy is not used on the operator group).

- [ ] **Step 1: Write the failing tests.** `TotpTests` with the RFC 6238 SHA-1 vectors (secret = ASCII `12345678901234567890`): 59 → `287082`, 1111111109 → `081804`, 1111111111 → `050471`, 1234567890 → `005924`, 2000000000 → `279037`, 20000000000 → `353130`; `Verify` accepts ±30 s, refuses ±60 s and a reused step; `Base32.Encode` of `"12345678901234567890"` → `GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ`. `OperatorAuthTests`: `Bootstrap_e_mails_a_setup_link_once`; `Setup_then_sign_in_needs_the_code` (password alone gives no access to `GET /api/operator/clients`; with a code it does); `Recovery_codes_work_once`; `Five_failures_lock_the_operator`; `Sessions_end_after_30_idle_minutes` (move `LastSeenAt` back 31 minutes → 401); `Client_cookies_cant_reach_the_console_and_back` (client admin cookie → 401 on `/api/operator/auth/me`; operator cookie → 401 on `/api/auth/me`); `Network_allow_list_hides_the_console`; `Support_cant_manage_operators`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS. **Step 5:** Commit `feat(0.29.4): operator accounts with authenticator codes`.

### Task 9: Console — clients, plans, usage

**Files:** Create `Features/Console/ClientUsage.cs`, `ConsoleClientEndpoints.cs`; Modify `PlatformJobs.cs`, `TenantProvisioning.cs` (if needed), `Subscriptions.cs`; Test `ConsoleClientTests.cs`.

**Interfaces — Consumes:** `Seats.CountAsync`, `Subscriptions.ApplyAsync`/`EndsOnChanged`, `PasswordLinks.IssueAsync`, `EmailOutbox.InvitationAsync`/`PasswordResetAsync`, `OperatorLog.Add`, `Sessions.RevokeAsync`.

**Interfaces — Produces:**
- `record UsageFigures(int Office, int Technicians, int Requesters, int ActivePeople30, DateTimeOffset? LastSignInAt, long StorageBytes, int WorkOrders30, int AiActionsMonth, decimal AiCostMonth, int Devices)`; `ClientUsage.MeasureAsync(DbContextOptions<CmmsDbContext> options, Guid tenantId, DateTimeOffset now, CancellationToken ct) -> Task<UsageFigures>` (tenant-bound context: storage = sum of `Attachment.Size`; AI = this UTC month's `AiCall` count and `EstimatedCost`; devices = unrevoked, unexpired sessions; active = distinct people signed in or seen in 30 days; work orders created in 30 days); `ClientUsage.RecordDayAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)` upserts one `UsageDay` per organization (daily job in `PlatformJobs.RunDailyAsync`).
- `/api/operator/clients` (policy `Operator` unless marked Owner):
  - `GET` → rows `{ id, name, slug, kind, state, endsOn, office, officeLimit, technicians, technicianLimit, requesters, overLimit, activePeople30, lastSignInAt, storageBytes, workOrders30, aiActionsMonth, aiCostMonth, usageDay }` (live seats; the rest from the latest `UsageDay`).
  - `POST` (Owner) `{ name, slug?, defaultLanguage, kind, officeUserLimit?, technicianLimit?, startsOn?, endsOn?, notes?, adminName, adminEmail }` → `{ id }`. Validation: name ≤ 200; slug unique (from `Slugify` when empty); language `en`/`ar`; office limit null or ≥ 1; technician limit null or ≥ 0; `endsOn ≥ startsOn`; Trial needs `endsOn`; admin e-mail valid and unused. Creates with `TenantProvisioning.CreateAsync(..., adminPassword: null)`, sets the plan, invites the admin, logs `ClientCreated`.
  - `GET /{id}` → exactly `{ id, name, slug, kind, state, startsOn, endsOn, notes, defaultLanguage, suspendedManually, stateChangedAt, readOnlyUntil, deletionDueOn, officeLimit, technicianLimit, usage, admins, history, exports, log }` with `admins: [{ id, fullName, email, invited, lastSignInAt }]` (active people with `settings.manage`), `history: [{ month: "yyyy-MM", users, workOrders }]` for 12 months (users = office + technicians from that month's last `UsageDay`, null if none; work orders created that month, live).
  - `PUT /{id}/plan` (Owner) `{ kind, officeUserLimit, technicianLimit, startsOn, endsOn, notes }` → same validation; before→after in `OperatorLog` and (without notes) in the client's activity log as CWorks; `EndsOnChanged` when Ends on changes; then `ApplyAsync`.
  - `POST /{id}/suspend` (Owner) `{ reason }` (required) → `SuspendedManually = true`, `SuspendedOn = today`, `ApplyAsync`.
  - `POST /{id}/reactivate` (Owner) `{ reason, endsOn?, noEnd }` → when Ends on has passed and neither a future `endsOn` nor `noEnd` is given → 400 "Choose a new end date, or no end."; else clears the manual flag, sets Ends on, `ApplyAsync`.
  - `POST /{id}/admins/{userId}/resend-invite` (Support allowed) → Invite or Reset as in Task 7; `POST /{id}/admins/{userId}/sign-out` (Support allowed) → revoke sessions, new security stamp, `SignedOutBefore = now`. Both logged.
- `GET /api/operator/log?clientId=&take=` (≤ 500, newest first).

- [ ] **Step 1: Write the failing tests:** `Owner_creates_a_trial_and_the_admin_is_invited`; `Validation_refuses_bad_plans` (office limit 0, Trial without end, used e-mail, duplicate slug); `Client_page_shows_counts_not_records` (create work orders and assets in the client; detail JSON top-level property names equal the list above exactly, and the serialized body contains no work-order title or asset name); `Plan_changes_are_logged_on_both_sides` (notes absent from the client's entry); `Extending_the_end_date_brings_a_paused_client_back`; `Reactivate_needs_a_future_end_date`; `Support_sees_but_cant_change` (Support → 403 on POST clients, PUT plan, suspend; 200 on GET and resend-invite); `Usage_is_recorded_daily` (run `RecordDayAsync` twice in a day → one row).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS. **Step 5:** Commit `feat(0.29.4): console clients, plans and usage`.

### Task 10: Organization export

**Files:** Create `Features/OrganizationExports.cs` (+ worker); Modify `Program.cs`, `ConsoleClientEndpoints.cs`, `PlatformJobs.cs`, `Tests/ApiTests.cs` (fixture `Export:PollMilliseconds = 200`); Test `OrganizationExportTests.cs`.

**Interfaces — Consumes:** `OrganizationTables.Discover(IModel)` from Task 11 if done first, else introduce it here (see Task 11) — whichever task runs first creates it in `Features/OrganizationEraser.cs`.

**Interfaces — Produces:**
- `OrganizationExports.LinkLife = 7 days`; `RequestAsync(CmmsDbContext db, string requestedBy, CancellationToken ct) -> Task<OrganizationExport>` (returns the queued/running one if any); `BuildAsync(IServiceProvider sp, Guid exportId, CancellationToken ct)`; `ExpireAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)` (daily: delete files of Ready exports past `ExpiresAt`, status Expired).
- `OrganizationExportWorker : BackgroundService` (singleton like `ImportWorker`; `Export:PollMilliseconds` default 5000, `Export:AutoRun` default true).
- Zip `{tenantId:N}/exports/{exportId:N}.zip`: `README.txt` (what's inside, date, organization), `data/Organization.json` (name, slug, settings, kind, dates; not `PlanNotes`), `data/{Entity}.json` per discovered table (camelCase, enums as strings), `files/{storageKey}` for every attachment and the logo. Left out: tables `PasswordHistory`, `PasswordLink`, `UserSession`, `OrganizationExport`; properties `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp`, `Hash`, `TokenHash`, `PushToken`, `SignUpTokenHash`. Built in a temp file, then `IFileStorage.SaveAsync`.
- Client: `POST /api/organization-exports` (settings.manage; works while read-only), `GET /api/organization-exports`, `GET /api/organization-exports/{id}/download` (410 once expired; sets `DownloadedAt`). Console (Owner): `POST /api/operator/clients/{id}/exports`, `GET /api/operator/clients/{id}/exports/{exportId}/download`.

- [ ] **Step 1: Write the failing tests:** `Export_contains_data_and_files_but_no_secrets` (org with an asset, a work order, an attachment; built zip has `data/Asset.json` with the asset number, `files/…` bytes equal the upload, and no entry text contains `"passwordHash"` or the security stamp); `One_export_at_a_time`; `Downloads_stop_after_7_days`; `Admins_can_export_while_read_only`; `Operators_can_export_and_download`.
- [ ] **Step 2–4:** FAIL → implement → PASS. **Step 5:** Commit `feat(0.29.4): full organization export`.

### Task 11: Deleting a client

**Files:** Create `Features/OrganizationEraser.cs` (moved from `PendingSignUps`), `deploy/aws/dr-purge-org.sh`; Modify `PendingSignUps.cs` (uses the eraser, behaviour unchanged), `ConsoleClientEndpoints.cs`, `.github/workflows/ci.yml` (add the script to the shellcheck line); Test `ClientDeletionTests.cs`.

**Interfaces — Produces:**
- `OrganizationTables.Discover(IModel model) -> IReadOnlyList<IEntityType>` (owned + child tables, the existing rules) and `OrganizationEraser.EraseAsync(CmmsDbContext db, Guid tenantId, Func<CancellationToken, Task<bool>> claim, CancellationToken ct) -> Task<bool>` (one transaction; `claim` runs first and can abort), `OrganizationEraser.CountsAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) -> Task<Dictionary<string,int>>`, `OrganizationEraser.StorageKeysAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) -> Task<List<string>>` (attachments, import files, logo, exports).
- `DELETE /api/operator/clients/{id}` (Owner) `{ confirmName, skipExportReason? }`: only Suspended or DueForDeletion; `confirmName` equals the name (trimmed, case-insensitive); needs an export with `ReadyAt ≥ now − 30 days` or a non-empty `skipExportReason`; counts and storage keys read first; rows erased (claim: state still Suspended/DueForDeletion); files deleted after the commit (failures counted, never thrown); `ClientDeletion` saved with `DatabaseCopiesGoneBy = today + Operator:DatabaseBackupDays (default 365)`, `LondonFileVersionsGoneBy = today + 90`; `OperatorLog` `ClientDeleted`; `{ deletionId }`.
- `GET /api/operator/deletions`; `POST /api/operator/deletions/{id}/ireland-purged` (Owner) → `IrelandPurgedAt/By`.
- `deploy/aws/dr-purge-org.sh <org-id> [--yes] [--also-london]`: reads the Ireland files bucket from the `cmms-dr` stack output `FilesCopyBucketArn` (eu-west-1); lists every version and delete marker under `<id without dashes>/` and `<id with dashes>/`; dry run by default (prints counts), `--yes` deletes in batches of 1000 with `--bypass-governance-retention`; `--also-london` does the same in the London files bucket. Run by the AWS administrator with their own credentials; the app never can.

- [ ] **Step 1: Write the failing tests:** `Deleting_removes_every_row_and_file_and_keeps_the_record` (suspended client with data and an attachment; delete with a fresh export → no rows with that TenantId in any table (reuse the `RowsOfAsync` idea from `PendingSignUpTests`), the stored file is gone, the `ClientDeletion` and the client's `OperatorLogEntry` rows remain, dates = today + 365 / + 90); `Delete_needs_the_right_state_name_and_export` (active → 400; wrong name → 400; no export and no reason → 400 "Export the data first, or tick “Delete without an export” and give a reason."; reason given → OK); `Unconfirmed_sign_ups_are_still_removed` (run the existing `PendingSignUpTests` unchanged); `Ireland_purge_is_marked_done`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement; `shellcheck -x deploy/aws/dr-purge-org.sh` clean. **Step 4:** PASS. **Step 5:** Commit `feat(0.29.4): delete a client with a deletion record`.

### Task 12: Client web — invitations, passwords, seats, read-only, export

**Files:** Create `web/src/pages/PasswordPages.tsx` (+`PasswordPages.test.tsx`), `components/SubscriptionBanner.tsx`, `subscription.ts` (+test), `pages/settings/seats.ts` (+test), `pages/settings/DataExportSettings.tsx`; Modify `App.tsx` (signed-out routes `/forgot-password`, `/set-password`), `pages/AuthPages.tsx` (a "Forgot password?" link under the password field; the "Create an organization" link already follows `/auth/options`), `pages/settings/SettingsPage.tsx` (users: "Send an invitation" switch in the add form that hides the password, an "Invited" badge, a "Send the link again" action, the seats line above the table; a "Your data" tab for settings managers), the app layout and `tech/TechApp.tsx` (banner), `tech/api.ts`, `tech/outbox.ts` (+`outbox.test.ts`), `auth` types for `me.subscription`, `locales/en.json`, `locales/ar.json`.

**Interfaces — Produces:**
- `subscriptionBanner(s: { state: string; endsOn: string | null; readOnlyUntil: string | null } | undefined, formatDate: (iso: string) => string): string | null` — only for `ReadOnly`: the spec banner with both dates; `null` otherwise.
- `seatsLine(s: { office: number; officeLimit: number | null; technicians: number; technicianLimit: number | null; requesters: number }, t): string` → "4 of 5 office users · 12 of 15 technicians · 31 requesters" (a type with no limit shows "4 office users").
- Phone: `tech/api.ts` maps a 423 with `X-Subscription: read-only` to a new `SendResult` `{ kind: 'paused' }`; `drain` puts the change back as `waiting` (tries unchanged) and returns `stoppedBy: 'paused'`; the Sync page and the job screen show "Your organization's CMX subscription has ended. These changes are kept on the phone and will be sent when it is renewed."

- [ ] **Step 1: Write the failing tests:** `subscription.test.ts` (ReadOnly with endsOn 2027-03-01 → "Your CMX subscription ended on 1 Mar. You can view and export your data until 15 Mar. Contact CWorks to renew."; Active → null; Arabic key exists); `seats.test.ts` (the spec line; unlimited types); `outbox.test.ts` `keeps changes waiting while the subscription is paused` (Review Focus 2: a paused answer leaves state `waiting`, `tries` unchanged, stops the loop, sends nothing after it; the next drain with a `done` answer sends it); `PasswordPages.test.tsx` (set-password shows the person's name and the rules, posts token + password, then goes to `/login` with the e-mail filled; a bad link shows the server's message; forgot-password always shows the same confirmation).
- [ ] **Step 2:** FAIL. **Step 3:** Implement with the 0.29.3 components. **Step 4:** `cmx-web` all PASS; `cmx-web-build` builds. **Step 5:** Commit `feat(0.29.4): invitations, forgot password and read-only in the app`.

### Task 13: Console web — sign-in and setup

**Files:** Create `web/src/operator/OperatorApp.tsx`, `api.ts` (+`api.test.ts`), `SignInPage.tsx`, `SetupPage.tsx`, `Shell.tsx`; Modify `App.tsx` (paths starting `/operator` render `<OperatorApp />` before the client sign-in check, like `/tech`).

**Interfaces — Produces:**
- `operatorApi<T>(path: string, init?)` → fetch `/api/operator${path}` with JSON, `credentials: 'same-origin'`; 401 → event `cmx:operator-signed-out` (never the client's `cmms:unauthorized`); errors as `{ status, message }` from the problem title.
- Routes: `/operator/sign-in` (e-mail + password, then a 6-digit code field with "Use a recovery code instead"), `/operator/setup?token=` (password → QR from `qrcode` + the secret as text → code → the 10 recovery codes with "I've saved these" before continuing), `/operator` (clients), `/operator/clients/:id`, `/operator/deletions`, `/operator/operators` (Owner), `/operator/log`.
- English only; Control Room look (graphite rail with Clients, Deletions, Operators, Log; signed-in operator and Sign out at the bottom).

- [ ] **Step 1: Write the failing tests:** `api.test.ts` (401 dispatches `cmx:operator-signed-out` and not `cmms:unauthorized`; problem title becomes the message); a `SetupPage` test (after confirming, recovery codes are shown and Continue stays disabled until "I've saved these" is ticked).
- [ ] **Step 2–4:** FAIL → implement → PASS + build. **Step 5:** Commit `feat(0.29.4): console sign-in and setup`.

### Task 14: Console web — clients, plans, exports, deletion, operators, log

**Files:** Create `web/src/operator/clients.ts` (+`clients.test.ts`), `ClientsPage.tsx`, `ClientPage.tsx`, `NewClientModal.tsx`, `PlanForm.tsx`, `DeleteClientModal.tsx`, `DeletionsPage.tsx`, `OperatorsPage.tsx`, `LogPage.tsx`.

**Interfaces — Produces:**
- `clients.ts`: `stateLabel(state) -> string` (Active, Ending soon, Read-only, Suspended, Due for deletion) with the Control Room status chip tone (Active done/green, Ending soon caution/yellow, Read-only warning/orange, Suspended and Due for deletion stopped/red); `filterClients(rows, filter: 'all'|'ending'|'over'|'readOnly'|'suspended'|'trials')`; `seatCell(used, limit) -> "4 / 5"` or `"4"`; `formatBytes(n)`.
- Clients list: the columns of Task 9's list, sortable, the six filters, "New client" (Owner).
- Client page: plan card (edit for Owner), state with read-only-until / deletion-due dates, Suspend / Reactivate (Reactivate asks for a new end date or "No end" when the current one has passed), administrators with Resend link / Sign out everywhere, usage figures, 12-month history (neutral bars), exports (Start / Download), operator log for the client, Delete (only Suspended or Due for deletion; type the name; export-or-reason; shows the deletion record and the purge command afterwards).
- Deletions page: records with "Ireland file copies: waiting for purge — run `deploy/aws/dr-purge-org.sh <id>`" and "Mark as purged" (Owner).
- Buttons an operator's role can't use are hidden for Support.

- [ ] **Step 1: Write the failing tests** (`clients.test.ts`): each state's label and tone; each filter (ending = Ending soon; over = `overLimit`; readOnly = Read-only; suspended = Suspended **or** Due for deletion; trials = kind Trial); `seatCell(4, 5) === "4 / 5"`, `seatCell(4, null) === "4"`.
- [ ] **Step 2–4:** FAIL → implement → PASS + build. **Step 5:** Commit `feat(0.29.4): console client screens`.

### Task 15: Deploy settings, docs and release notes

**Files:** Modify `infra/aws/cmms.yml`, `.github/workflows/deploy-aws.yml`, `infra/azure/main.bicep` (default `allowRegistration` false), `docs/SECURITY_AND_BACKUPS.md`, `CHANGELOG.md`; Create `docs/CLIENT_CONSOLE.md`.

- [ ] **Step 1:** `cmms.yml`: `AllowRegistration` default `"false"`; new parameters `OperatorBootstrapEmail`, `OperatorNotifyEmail`, `OperatorAllowedNetworks` (default empty) → env `Operator__BootstrapEmail`, `Operator__NotifyEmail`, `Operator__AllowedNetworks` (omitted when empty, like `Email__AllowedOrganizations`). `deploy-aws.yml`: `ALLOW_REGISTRATION` default `'false'`; pass `vars.CMMS_OPERATOR_BOOTSTRAP_EMAIL`, `vars.CMMS_OPERATOR_NOTIFY_EMAIL`, `vars.CMMS_OPERATOR_ALLOWED_NETWORKS`; the summary line says whether each is set (never the value).
- [ ] **Step 2:** `docs/CLIENT_CONSOLE.md`: first operator (set the GitHub variable, deploy, use the e-mailed link within 24 hours), plans and types, the cycle with its numbers, read-only behaviour (web, phone, jobs), export, delete and the Ireland purge script, operator roles, sign-up closed. `SECURITY_AND_BACKUPS.md`: what deletion erases at once, what expires (database copies ≈ 12 months, London file versions 90 days) and the manual Ireland purge.
- [ ] **Step 3:** `CHANGELOG.md` 0.29.4 entry in the project's style (what changed for CWorks, for client administrators, for technicians).
- [ ] **Step 4:** Run the full local gate (`/Users/mohamedfahmy/Projects/cmx-helpers/gate.sh` with `WT` and branch set to this worktree): server Release build + all tests, web build + tests, actionlint (`-no-color`), cfn-lint, check-boundaries, shellcheck, security check. All green.
- [ ] **Step 5:** Commit `docs(0.29.4): console deploy settings, docs and changelog`.

Release (`scripts/release.sh 0.29.4`), merging and pushing wait for the owner.
