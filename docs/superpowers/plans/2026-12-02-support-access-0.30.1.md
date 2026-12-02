# CMX 0.30.1 CWorks Support Access Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let any console operator (Owner or Support) press **Open client** and work inside a client's organization as a hidden "CWorks
support" account with full administrator access, with every change shown as "CWorks (name)", the client always told, and the visit
ending with the console session.

**Architecture:** One hidden `AppUser` per organization (`IsSupportAccount`, no roles, every permission through `PermissionService`) is
created on the first visit. The console endpoint records a `SupportVisit` and calls a new public gate method,
`SignInGate.StartSupportVisitAsync`, which starts a `UserSession` linked to the visit and writes the normal client cookie. On every
request `Sessions.ValidateAsync` recognises a support session, checks the operator's console session, CWorks' allowed networks and the
client's standing, touches the console session, and puts the operator's name and a support flag in `HttpContext.Items`, where
`HttpTenantContext`, `OrgNetworks` and `SubscriptionGate` read them.

**Tech Stack:** ASP.NET Core 10 minimal APIs, ASP.NET Core Identity 10, EF Core 10 / SQL Server, xUnit + `SkippableFact` + `ApiFixture`,
React 19 + Mantine 8 + react-query + Vitest (no DOM).

**Spec:** `docs/superpowers/specs/2026-12-01-support-access-0.30.1-design.md` (approved 1 Dec 2026). Section numbers (§6.3 …) refer to
it. Read it before any task. 0.30.0 is merged and live (main 2f433e8); plan against that code.

## Global Constraints

- Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/support-access`, branch `feature/support-access`. Helpers in
  `H=/Users/mohamedfahmy/Projects/cmx-helpers` (always pass `WT=$WT`; their default is an old worktree). Server tests:
  `WT=$WT $H/cmx-test "FullyQualifiedName~<TestClass>"`. Migration: `WT=$WT $H/cmx-ef <Name>`. Web tests: `WT=$WT $H/cmx-web <filter>`.
  Web build: commit first, then `BRANCH=feature/support-access $H/cmx-web-build`. Never run `npm` on the Mac. **One SQL-backed command at a
  time** (`cmmsx-sql-1` runs out of memory); implementers run filtered tests only; full suites are the controller's. If tests stall, drop only
  leftover `CmmsTest_%` databases.
- Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Only Task 11 (the controller, under the owner's 1 Dec
  go-ahead for 0.30.1) merges, releases, pushes or deploys.
- Never print, log or commit the database password, signing key, master key, tokens, TOTP secrets, recovery codes or visitors' IP
  addresses. Logs carry ids only. Keep the owner's e-mail out of everything; refer to the Drive folder as "Drive `01 CMMS/1000 CMX`".
- Owner decisions (spec §2) are fixed: CWorks can always go in, client always told (D1); full administrator access always (D2); Owners and
  Support both (D3); identity actions allowed (D4); one hidden account per organization (D5).
- Exact values: account full name **`CWorks support`** (same in Arabic); actor name **`CWorks ({operator FullName})`**; reason optional,
  at most **200** characters; console Visits list shows the last **20**; at most **one e-mail per organization per day** in the
  organization's time zone, none while `SetupSince` is set, none for `PlanKind.Internal`; the console session's **8 h** maximum and
  **30 min** idle limit (`OperatorAuth.SessionLife`, `IdleLimit`), touched at most once a minute (`OperatorAuth.TouchEvery`) by use in
  the client too; banner on the office web through the alert bell's existing 2-minute `/alerts` call; technician view through its
  15-minute `/auth/me` refresh (no new polling).
- End reasons, stored as text in `SupportVisit.EndedHow`: `Left`, `ConsoleSignedOut`, `ConsoleSessionEnded`, `OperatorChanged`,
  `OpenedAnother`, `Network`, `ClientUnavailable`.
- Event and log names: client activity `SupportVisitStarted`, `SupportVisitEnded` (entity `AppUser`, the support account's id); operator
  log `ClientOpened`, `ClientVisitEnded`; outbox event key `support.visit`.
- Client-facing text in English and Arabic: server through `Translator.T(...)` with Arabic in `server/FourC.Cmms.Api/Localization/ar.json`
  (keys are the English text); web in `web/src/locales/en.json` and `ar.json`. `ArabicCoverageTests`, `locales.test.ts` and
  `alignment.test.ts` stay green. The console (`/operator`) stays English only (`OperatorAuth.Problem`).
- Server tests are `[SkippableFact]` beginning `Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");`, using `Loop.cs`
  (`OrgAsync`, `UserAsync`, `Ok`, `Bad`, `DbAsync`, `RowsAsync`) and `OperatorAuthTests` (`OperatorAsync`, `SignedInAsync`).
- Guard tests must stay green: `AuditScopeTests`, `NameColumnTests`, `SignInPathGuardTests` (sessions start only in `SignInGate.cs` /
  `Sessions.cs`), `GuardFilterLiftTests`, `ArabicCoverageTests`. Keep `FourC.Cmms.Api`'s `AssemblyVersion` pinned to 1.0.0.0 (0.30.0 R76).
- Rulings made during the build go to Drive `01 CMMS/1000 CMX`, `CMX 0.30.1 decisions made during the build.md` (R1…, each with "cost if
  wrong"); the controller writes it.

## Review Focus

1. **Two tabs, then Open another client.** The browser's one client cookie now belongs to the new visit, so an old tab would save into
   the wrong organization. Every response on a support session carries `X-Support-Visit: <visit id>`; the web compares it with the visit it
   loaded and reloads to `/` when it differs. Tests in Tasks 3 and 8.
2. **The client becomes suspended mid-visit.** Suspension revokes every session; the visit must end with `ClientUnavailable` and its end
   lines must be written, not left open. Test in Task 4.
3. **The operator is deactivated or reset mid-visit** (in another browser, by another Owner). The next client request is refused and the
   visit ends with `OperatorChanged`. Test in Task 4.
4. **Two operators in the same client at once.** Each request's changes carry its own operator's name, the banner names both. Tests in
   Tasks 3 and 6.
5. **An Arabic organization.** The e-mail, banner and activity labels are Arabic; operator names stay as written. Tests in Tasks 6 and 8.

---

### Task 0: Baseline

**Files:** none changed.

- [ ] **Step 1:** Confirm `$WT` is on `feature/support-access` rebased onto main 2f433e8 (`git -C $WT log --oneline -4`).
- [ ] **Step 2:** `WT=$WT BRANCH=feature/support-access bash $H/gate.sh`; read `$H/gate.log`. Expected: `SERVER_EXIT=0`, `WEB_EXIT=0`,
  `BASH-N-OK`, `SHELLCHECK-OK`, `ACTIONLINT-OK`, security check passing. Record server and web counts as R1. If the server run is killed for
  memory, run it in two halves (A–L, M–Z by `FullyQualifiedName`) as 0.30.0's R1 did, and record that.

### Task 1: Schema and the support account

**Files:**
- Modify: `server/FourC.Cmms.Core/Identity/Identity.cs` (`AppUser`, `People()`), `server/FourC.Cmms.Core/Identity/UserSession.cs`,
  `server/FourC.Cmms.Core/Data/CmmsDbContext.cs`, `server/FourC.Cmms.Core/Auditing/AuditScope.cs`,
  `server/FourC.Cmms.Api/Infrastructure/Infrastructure.cs` (`PermissionService.GetAsync`)
- Create: `server/FourC.Cmms.Core/Platform/SupportVisit.cs`, `server/FourC.Cmms.Api/Features/Support/SupportAccounts.cs`,
  `server/FourC.Cmms.Core/Data/Migrations/<timestamp>_SupportAccess0301.cs` (generated)
- Test: `server/FourC.Cmms.Tests/SupportAccountTests.cs`

**Interfaces (Produces):**
- `AppUser.IsSupportAccount` (`bool`). `People()` = `users.Where(u => !u.IsServiceAccount && !u.IsSupportAccount)`.
- `SupportVisit : Entity, ITenantOwned` — `Guid TenantId, Guid OperatorId, string OperatorName (200), Guid OperatorSessionId,
  Guid? UserSessionId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string? EndedHow (30), string? Reason (200)`; indexes
  `(TenantId, StartedAt)` and `(OperatorSessionId)`; DbSet `SupportVisits`; listed in `AuditScope.Excluded` (`// 0.30.1`).
- `static class SupportVisitEnds { const string Left, ConsoleSignedOut, ConsoleSessionEnded, OperatorChanged, OpenedAnother, Network,
  ClientUnavailable; }` in `SupportVisit.cs` (values equal the names).
- `UserSession.SupportVisitId` (`Guid?`).
- `SupportAccounts` (static, `Features/Support/SupportAccounts.cs`): `const string FullName = "CWorks support";`
  `static string ActorName(string operatorName) => $"CWorks ({operatorName})";`
  `static Task<AppUser> EnsureAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)` — returns the organization's support account,
  creating it (via `TenantProvisioning.NewUser(tenantId, FullName, <address on an `.invalid` domain, like `ServiceAccountEndpoints.EmailOf`>)`,
  no password, `IsSupportAccount = true`, no roles, no sites) and saving; a second call returns the same row; safe under two concurrent
  calls (unique filtered index on `(TenantId) WHERE IsSupportAccount = 1`, retry the read on a duplicate-key error).
- `PermissionService.GetAsync`: when the user row is an active support account, returns `Permissions.All` codes (cached like the rest).

- [ ] **Step 1: Write the failing tests** in `SupportAccountTests`:
  - `People_leaves_out_the_support_account` (db-free `[Fact]`): an in-memory list of three `AppUser`s (person, service, support)
    `.AsQueryable().People()` yields only the person.
  - `Ensure_creates_one_hidden_account` (Skippable): `OrgAsync`; `EnsureAsync` twice → same id; row has `IsSupportAccount`, `FullName ==
    "CWorks support"`, `PasswordHash == null`, no `UserRoles`, empty `SiteIds`; concurrent `Task.WhenAll` of two calls → one row.
  - `Support_account_has_every_permission` (Skippable): `PermissionService.GetAsync(id)` equals `Permissions.All` codes.
  - `Schema_has_support_visits` (Skippable): `DbAsync` adds and reads back a `SupportVisit` and a `UserSession` with `SupportVisitId`.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportAccountTests"`. Expected: FAIL (compile errors).
- [ ] **Step 3:** Add the members, mappings and `SupportAccounts`; run `WT=$WT $H/cmx-ef SupportAccess0301`; read the migration: it only
  adds (one column on `AspNetUsers`, one on `UserSessions`, the `SupportVisits` table, the indexes).
- [ ] **Step 4:** Run the tests again, then `FullyQualifiedName~AuditScopeTests|FullyQualifiedName~NameColumnTests|FullyQualifiedName~SeatTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): support account and visits schema`.

### Task 2: Hidden from the client

Spec §6.6. The account has no roles, so role-based pickers already skip it; these are the places that don't.

**Files:**
- Modify: `Features/AuthEndpoints.cs` (sign-up owner pick ~:200 → `.People()`; `/me` two-step nudge ~:467–472: none for the support
  account), `Features/AdminEndpoints.cs` (`GET /users` ~:47 leaves it out; `PUT /users/{id}` ~:100, invite ~:135, password ~:155 answer 404
  for it), `Features/AnonymiseEndpoints.cs` (preview/POST 404; same-name check ~:129 skips it), `Features/DeviceEndpoints.cs` (list,
  sign-out, sign-out-everywhere 404 for it), `Features/AccessReviewRows.cs` (`BuildAsync` ~:69 leaves it out), `Features/AccessReviews.cs`
  (deactivate decision on it refused), `Features/Console/ClientUsage.cs` (devices count ~:44 leaves out sessions with `SupportVisitId`),
  `Features/OrganizationExports.cs` (`SupportVisits` in `LeftOutTables`; `AppUser.json` leaves out the support row),
  `Features/TwoStepRules.cs` (`RequiredAsync` false for it), the person's own two-step, passkey and password endpoints under
  `/api/auth/me/…` (`TwoStepEndpoints`, `PasskeyEndpoints`, the change-password endpoint) refuse it.
- Test: `server/FourC.Cmms.Tests/SupportHiddenTests.cs`

**Interfaces:**
- Consumes: `SupportAccounts.EnsureAsync`, `AppUser.IsSupportAccount` (Task 1).
- Produces: `SupportAccounts.NotHere` = `"Not available in a CWorks support visit."` (403 text for the person's own two-step, passkey and
  password endpoints, through `Translator.T`, Arabic added).

- [ ] **Step 1: Write the failing tests** (Skippable; each creates the account with `EnsureAsync` after `OrgAsync`):
  - `Not_in_users_lookup_or_seats`: `GET /api/users` and `/api/users/lookup` don't contain its id; `/api/users/seats` counts unchanged.
  - `User_endpoints_answer_not_found`: `PUT /api/users/{id}`, `POST …/invite`, `POST …/password`, `GET …/devices`,
    `POST …/sign-out-everywhere`, anonymise preview and POST → 404.
  - `Not_an_access_review_row`: start an access review; its rows don't include the id; a deactivate decision on it → 400 or 404.
  - `Not_in_usage_devices` : a `UserSession` with `SupportVisitId` set is not counted by `ClientUsage`.
  - `Left_out_of_the_export`: build an export; `data/AppUser.json` lacks the id; no `SupportVisit.json`.
  - `Never_required_two_step`: organization requires two-step for Everyone → `TwoStepRules.RequiredAsync(account)` is false.
  - `Sign_up_owner_is_a_person`: with the support row created first (lower id forced), the confirm-email owner pick returns the person.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportHiddenTests"`. Expected: FAIL.
- [ ] **Step 3:** Make the changes listed under Files. Prefer `.People()` where a query lists people; add `|| u.IsSupportAccount` to the
  existing `IsServiceAccount` refusals where the answer must be 404 rather than the service-account message.
- [ ] **Step 4:** Run `SupportHiddenTests`, then `FullyQualifiedName~AdminEndpointTests|FullyQualifiedName~AccessReviewTests|FullyQualifiedName~ExportTests|FullyQualifiedName~ArabicCoverageTests`
  (use the classes that exist under those names). Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): the support account stays out of people, seats, reviews and exports`.

### Task 3: Opening a client

Spec §6.2–6.3, §6.7.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Support/SupportVisits.cs`
- Modify: `Features/SignInGate.cs` (new public method), `Features/Console/ConsoleClientEndpoints.cs` (route + page field),
  `Infrastructure/Sessions.cs` (support branch, Task 4 completes it), `Infrastructure/Infrastructure.cs` (`HttpTenantContext.UserName`),
  `Features/AuthEndpoints.cs` (`/me` fields, leave endpoint), `server/FourC.Cmms.Tests/SignInPathGuardTests.cs` (a positive assertion)
- Test: `server/FourC.Cmms.Tests/SupportVisitTests.cs`

**Interfaces (Produces):**
- `SignInGate.StartSupportVisitAsync(HttpContext http, AppUser account, SupportVisit visit, CancellationToken ct) : Task<UserSession>` —
  `Sessions.StartAsync` with `SessionLimits(null, null)`, lifetime `OperatorAuth.SessionLife`, then `session.SupportVisitId = visit.Id`,
  `visit.UserSessionId = session.Id`, saves, and writes the client cookie with `IsPersistent = false` and `Items[Sessions.Key]`. No
  one-session question, no sign-in alert, no `LastLoginAt`, no `SignedIn` entry (the visit entries replace it).
- `SupportVisits` (static): `const string ItemKey = "cmx.support"` (value: `SupportRequest(Guid VisitId, string ActorName)`, a record in the
  same file); `const string VisitHeader = "X-Support-Visit"`; `static SupportRequest? Of(HttpContext http)`;
  `static Task EndAsync(CmmsDbContext db, IMemoryCache cache, IQueryable<SupportVisit> which, string how, CancellationToken ct)` — sets
  `EndedAt`/`EndedHow` on open ones, revokes their `UserSession`s (`Sessions.RevokeAsync`), writes `SupportVisitEnded` (changes `{ how,
  minutes }`, `userName` = actor name) in each client and `OperatorLog.Add(…, "ClientVisitEnded", clientId, clientName, new { how, minutes })`.
- Console route `POST /api/operator/clients/{id:guid}/open` (both roles), body `OpenClientInput(string? Reason)`. Order:
  1. `Clients(db)` → 404 when missing or being deleted; `SignUpPendingSince != null` → 400 "This organization hasn't confirmed its sign-up.";
     `!IsActive || State >= SubscriptionState.Suspended` → 400 "Reactivate the client first."; reason over 200 → 400.
  2. End this console session's open visits with `OpenedAnother`.
  3. `EnsureAsync`; add `SupportVisit`; `OperatorLog.Add(db, me.FullName, me.Id, "ClientOpened", id, tenant.Name, null, reason)`;
     `AuditLog.Event(clientDb, "AppUser", account.Id, "SupportVisitStarted", new { operatorName = me.FullName, reason }, id, account.Id,
     SupportAccounts.ActorName(me.FullName))`. (Task 6 adds the e-mail call here.)
  4. `StartSupportVisitAsync`; answer `{ ok = true }`.
- `PageAsync` adds `visits`: last 20 `{ operatorName, startedAt, endedAt, endedHow, reason }`, newest first.
- `HttpTenantContext.UserName` returns `SupportVisits.Of(http)?.ActorName` first.
- `/api/auth/me` adds `support: { visitId, clientId, clientName, operatorName } | null` (this request's visit) and
  `supportVisits: string[]` (operator names of the organization's open visits whose console session is usable; Task 6 fills it).
- `POST /api/auth/support/leave` (signed-in, support session only, else 404): ends the visit with `Left`, signs out of
  `IdentityConstants.ApplicationScheme`, answers `{ clientId }`.
- Every response on a support session carries `X-Support-Visit: <visit id>` (set where `Sessions.ValidateAsync` sets the item).

- [ ] **Step 1: Write the failing tests** in `SupportVisitTests` (console client from `SignedInAsync(fx, await OperatorAsync(fx, role))`;
  after `open`, the same `HttpClient` holds the client cookie):
  - `Owner_and_support_can_open` (Theory, both roles): `open` → 200; `GET /api/auth/me` → `support.clientId == org.Tenant`, permissions
    equal `Permissions.All`; `GET /api/work-orders` → 200.
  - `Changes_show_the_operator`: in the visit create an asset; its audit entry `UserName == "CWorks (Owner Person)"`, `UserId` = account id.
  - `Name_survives_claims_refresh`: on a fixture subclass overriding `SecurityStampValidatorOptions.ValidationInterval = TimeSpan.Zero`
    (every request rebuilds the claims, putting `full_name` back to "CWorks support"), a change made in a visit still has `UserName ==
    "CWorks (Owner Person)"`.
  - `Opening_is_logged_twice`: operator log has `ClientOpened` with the reason; client audit has `SupportVisitStarted` with `operatorName`
    and reason; no `SignedIn` entry for the account.
  - `Refused_for_suspended_deleting_or_pending`: suspended → 400 "Reactivate the client first."; being deleted → 404; reason of 201
    characters → 400.
  - `Opening_another_ends_the_first`: open A then B in one console session → A's visit `EndedHow == "OpenedAnother"`, A's session
    revoked; `X-Support-Visit` on B's responses equals B's visit id.
  - `Two_operators_at_once`: Owner and Support in two clients open the same organization; each creates an asset; the names differ.
  - `Leave_ends_and_returns`: `POST /api/auth/support/leave` → `{ clientId }`; visit `Left`; next `/api/auth/me` → 401; operator log
    `ClientVisitEnded`.
  - `Leave_is_not_for_people`: an ordinary signed-in person → 404.
  - In `SignInPathGuardTests.Only_the_gate_starts_app_sessions`, assert a hit for `StartSupportVisitAsync`'s `Sessions.StartAsync` lies in
    `Features/SignInGate.cs`, and that `Features/Console/` has no `Sessions.StartAsync` hit.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportVisitTests|FullyQualifiedName~SignInPathGuardTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement the interfaces above. In `Sessions.ValidateAsync`, load `SupportVisitId` with the session's cached state; for a
  support session read the visit (operator id, name, console session id, `EndedAt`) and set `http.Items[SupportVisits.ItemKey]` and the
  response header on every request (Task 4 adds the checks).
- [ ] **Step 4:** Run the same filter. Expected: PASS. Also `FullyQualifiedName~SignInGateTests|FullyQualifiedName~ConsoleClientTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): open a client from the console`.

### Task 4: How a visit ends

Spec §6.3.

**Files:**
- Modify: `Infrastructure/Sessions.cs` (support checks), `Features/Console/ConsoleOperatorEndpoints.cs` (sign-out ~:177, deactivate
  ~:392, reset sign-in ~:430), `Features/PlatformJobs.cs` (`TickAsync`), `Features/Support/SupportVisits.cs`
- Test: `server/FourC.Cmms.Tests/SupportVisitEndTests.cs`

**Interfaces:**
- Consumes: `SupportVisits.EndAsync`, `SupportVisitEnds` (Tasks 1, 3); `OperatorAuth.Usable`, `SessionLife`, `IdleLimit`, `TouchEvery`;
  `NetworkAllowList.Allows(IPAddress?)`; `VisitorAddress.Ip(HttpContext, IConfiguration)`.
- Produces: `SupportVisits.CloseStaleAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct) : Task<int>` (hourly, from
  `PlatformJobs.TickAsync` as `"Closing ended support visits"`).

Rules in `Sessions.ValidateAsync` for a support session, before the organization's own checks (which it skips: no idle/maximum limit, no
password expiry):
1. The visit is open, the console session row exists and `OperatorAuth.Usable(revokedAt, expiresAt, lastSeenAt, now)` holds, and the
   operator is active; else end the visit (`ConsoleSessionEnded`, or `OperatorChanged` when the operator is inactive or the session was
   revoked by Reset sign-in) and refuse with the revoked signal.
2. `NetworkAllowList.Allows(VisitorAddress.Ip(...))`; else end with `Network` and refuse.
3. The client is active and below `Suspended` and not being deleted; else end with `ClientUnavailable` and refuse.
4. When `now - consoleSession.LastSeenAt >= OperatorAuth.TouchEvery`, update the console session's `LastSeenAt` (idle counts use in
   either place).
The cached state may be up to 60 s old, as for every session (spec §6.3).

- [ ] **Step 1: Write the failing tests** (Skippable):
  - `Console_sign_out_ends_visits`: open, then console `POST /api/operator/auth/sign-out` → visit `ConsoleSignedOut`; client call → 401.
  - `Reset_or_deactivate_ends_visits` (Theory): another Owner resets or deactivates the operator → next client call 401, visit
    `OperatorChanged`.
  - `Console_idle_or_maximum_ends_visit`: set the console session's `LastSeenAt` 31 minutes back (and separately `ExpiresAt` in the
    past) and clear the cache → client call 401, visit `ConsoleSessionEnded`.
  - `Client_use_keeps_the_console_alive`: set `LastSeenAt` 2 minutes back; a client call → console session `LastSeenAt` within the last
    few seconds; console `GET /api/operator/clients` → 200.
  - `Outside_cworks_networks_ends_visit`: on a fixture with `Operator:AllowedNetworks` set and the viewer header pointing outside it after
    opening from inside → client call 401, visit `Network`.
  - `Suspension_mid_visit_ends_it`: suspend the client from the console → client call 401; `CloseStaleAsync` writes the end lines; visit
    `ClientUnavailable` with `SupportVisitEnded` in the client log (Review Focus 2).
  - `Stale_visits_are_closed_once`: a visit whose console session expired gets one `ClientVisitEnded` from `CloseStaleAsync`; a second run
    writes nothing.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportVisitEndTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement the rules above and the three console hooks (`EndAsync` over visits whose `OperatorSessionId` is the ended
  session, or whose `OperatorId` is the reset/deactivated operator), and `CloseStaleAsync` (open visits whose user session is revoked or
  expired, whose console session is unusable, or whose operator is inactive; pick the end reason in that order of evidence:
  client unavailable when the client is suspended or deleting, else operator changed, else console session ended).
- [ ] **Step 4:** Run the same filter, then `FullyQualifiedName~OperatorAuthTests|FullyQualifiedName~SessionLimitTests|FullyQualifiedName~SubscriptionTests`
  (classes as named in the repo). Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): a visit ends with the console session`.

### Task 5: The client's rules and stages

Spec §6.4, §6.6 (sign-in rules).

**Files:**
- Modify: `Features/OrgNetworks.cs` (`RefusesAsync` ~:207 and `RefusedAsync` ~:85 skip support requests), `Features/Subscriptions/SubscriptionGate.cs`
  (setup bypass for support, import-running refusal), `Features/SecurityEndpoints.cs` (~:108 networks save in a visit),
  `Features/Support/SupportVisits.cs`
- Test: `server/FourC.Cmms.Tests/SupportRulesTests.cs`

**Interfaces:**
- Consumes: `SupportVisits.Of(HttpContext)` (Task 3); `LegacyImportJobs`, `LegacyJobKind.Import`, `LegacyJobStatus`.
- Produces: `SupportVisits.ImportRunning` = `"A 4CSQL import is running into this organization. Changes open when it ends."` (423, code
  `support-import-running`, through `Translator.T` with Arabic); networks input gains `bool ConfirmClientNetworks`; refusal text
  `"Confirm that this list includes the client's office networks."` (400, field `confirmClientNetworks`, Arabic added).

Rules:
- Allowed networks (0.30.0) never refuse a support request; CWorks' own list (Task 4) applies instead.
- `SubscriptionGate`: for a support request, `InSetup` does not refuse **unless** the client has a `LegacyImportJob` of kind `Import` in
  status `Starting`, `Running` or `Stopping` (then `ImportRunning`). Read-only and ended standings refuse as for anyone.
- Saving allowed networks in a visit: `OrgNetworks.Check` (own address) is skipped; a non-empty list needs `ConfirmClientNetworks`.
  Clearing the list needs nothing.

- [ ] **Step 1: Write the failing tests** (Skippable):
  - `Client_rules_do_not_block_the_visit`: the organization sets allowed networks (excluding the test address), requires two-step for
    Everyone, idle 15 min, one session per person; open → client calls 200 and a change saves; an ordinary admin of the organization is
    still refused by networks (403) as before.
  - `Setup_stage_allows_support_changes`: `SetupSince` set → support change 200; the client's own admin → 423 `organization-setup`.
  - `Import_running_is_look_only` : add a running `Import` job → support change 423 `support-import-running`; a `Check` job → 200.
  - `Read_only_stays_read_only`: client state `ReadOnly` → support change 423 `subscription-read-only`; GETs 200.
  - `Networks_save_needs_the_tick`: in a visit, PUT a non-empty list without the tick → 400 field `confirmClientNetworks`; with it → 200
    and audit `SettingsChanged` by `CWorks (Owner Person)`; outside a visit the 0.30.0 own-address rule is unchanged.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportRulesTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement the rules.
- [ ] **Step 4:** Run the filter, then `FullyQualifiedName~OrgNetworkTests|FullyQualifiedName~SubscriptionGate|FullyQualifiedName~ArabicCoverageTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): support visits follow CWorks' rules and the client's stage`.

### Task 6: Telling the client (server)

Spec §6.5.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Support/SupportNotice.cs`
- Modify: `Features/EmailTemplates.cs`, `Localization/ar.json`, `Features/AlertEndpoints.cs` (response field),
  `Features/AuthEndpoints.cs` (`/me.supportVisits`), `Features/SecurityOverview.cs` (support line data), `Features/AccessReviews.cs` and
  `Features/AccessReviewRows.cs` (visits section), `Features/Console/ConsoleClientEndpoints.cs` (call the notice)
- Test: `server/FourC.Cmms.Tests/SupportNoticeTests.cs`

**Interfaces:**
- `SupportNotice.QueueAsync(CmmsDbContext clientDb, EmailOutbox outbox, Tenant tenant, string operatorName, string? reason,
  DateTimeOffset at, CancellationToken ct) : Task` — skips when `tenant.Kind == PlanKind.Internal`, when `tenant.SetupSince != null`, or
  when another visit of this tenant started earlier the same local day (`SubscriptionRules.Today(tenant.Settings.TimeZone, …)`);
  recipients: `UserIdsWithPermissionAsync(db, Permissions.SettingsManage)` people, active, not anonymised (as `SubscriptionReminders`);
  `QueueAsync(..., "support.visit", ..., ignoreToggles: true, ignoreEnabled: true, keepActor: true, system: true)`.
- `EmailTemplates.SupportVisitStarted(org, string operatorName, DateTimeOffset at, string? reason)`: subject
  `"CWorks support opened your CMX organization"`; paragraph `"CWorks support ({0}) opened your CMX organization at {1} to help you."`,
  then `"Reason: {0}"` when given, then `"Every change they make is listed in your activity log as CWorks ({0})."`; time in the
  organization's zone with `Translator.Date`/time helpers; Arabic for each string in `ar.json`.
- `SupportVisits.ActiveNamesAsync(CmmsDbContext db, Guid tenantId, DateTimeOffset now, CancellationToken ct) : Task<string[]>` — operator
  names of open visits whose console session is usable, distinct, ordered.
- `/api/alerts` response adds `SupportVisits` (`string[]`); `/me.supportVisits` uses the same method.
- Security overview response adds `supportAccountId` (`Guid?`, null until the first visit) for the Settings › Security line.
- Access review: `supportVisits: [{ operatorName, startedAt, endedAt, reason, changes }]` for the review's period (from the previous
  signed-off review's `SignedOffAt`, else 90 days before `StartedAt`, to now or `SignedOffAt`); `changes` = audit entries in that tenant by
  the support account between start and end whose `UserName` is the visit's actor name. In the GET, the JSON download and, at sign-off, in
  the `Snapshot` before the `Fingerprint` is computed.

- [ ] **Step 1: Write the failing tests** (Skippable):
  - `One_email_a_day`: open twice the same day → one `support.visit` row to the admin; with `TimeZone` set so "tomorrow" starts, a visit
    after local midnight → a second row.
  - `No_email_in_setup_or_internal` (Theory): `SetupSince` set, or `Kind = Internal` → no row; the audit `SupportVisitStarted` is still
    written.
  - `Email_in_arabic` : organization language `ar` → subject equals the Arabic in `ar.json` for the English subject (Review Focus 5).
  - `Alerts_and_me_name_the_visitors`: two operators inside → `/api/alerts` `supportVisits` for an ordinary person lists both names; after
    one leaves, one name.
  - `Access_review_lists_visits`: a visit with two changes → the review JSON has one visit with `changes == 2`; after sign-off the snapshot
    contains it and `/trust/verify` still verifies the fingerprint.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportNoticeTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement, and call `SupportNotice.QueueAsync` from the console `open` route after the visit is recorded.
- [ ] **Step 4:** Run the filter, then `FullyQualifiedName~AccessReviewTests|FullyQualifiedName~AlertTests|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~EmailTemplateTests`
  (as named in the repo). Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): the client is told about support visits`.

### Task 7: Console web

Spec §6.2.

**Files:**
- Modify: `web/src/operator/ClientPage.tsx`, `web/src/operator/clients.ts` (types)
- Test: `web/src/operator/screens.test.tsx` (or a new `supportOpen.test.tsx` beside it)

**Interfaces:**
- Consumes: `POST /operator/clients/{id}/open` `{ reason }`; page field `visits` (Task 3).
- Produces (exported for tests): `OPEN_CLIENT_NOTE` (the dialog text from spec §6.2, with the client name and operator name filled in),
  `canOpen(state: string): boolean` (false for `Suspended` and `DueForDeletion`), `Visits` (list component), `visitEnd(how)`
  (`Left` → "Left", `ConsoleSignedOut` → "Signed out of the console", `ConsoleSessionEnded` → "Console session ended",
  `OperatorChanged` → "Operator reset or deactivated", `OpenedAnother` → "Opened another client", `Network` → "Outside CWorks' networks",
  `ClientUnavailable` → "Client suspended or deleted", open → "Still inside").

- [ ] **Step 1: Write the failing tests:** `canOpen` cases; `renderHtml` of the dialog contains the client name, "CWorks (Owner Person)",
  "once a day" and the reason field with `maxlength="200"`; `Visits` renders 20 rows from 25 given, newest first, and each `visitEnd`
  label; the button shows for a Support operator (not only Owner).
- [ ] **Step 2:** `WT=$WT $H/cmx-web src/operator`. Expected: FAIL.
- [ ] **Step 3:** Implement: **Open client** in the header beside the both-roles actions, the confirm modal (existing `ConfirmModal`
  pattern) with an optional `Textarea` reason, POST, then `window.location.assign('/')`; on 400 show the server's text. Visits section
  under the history.
- [ ] **Step 4:** Run the filter. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): Open client in the console`, then `BRANCH=feature/support-access $H/cmx-web-build`. Expected: build
  OK (fix and commit again if not).

### Task 8: Client web

Spec §6.5 (banner, strip), §6.4 (networks tick), Review Focus 1.

**Files:**
- Create: `web/src/support.ts`, `web/src/support.test.ts`, `web/src/components/SupportBanner.tsx`
- Modify: `web/src/components/AppLayout.tsx` (~:182 beside `SubscriptionBanner`), `web/src/tech/TechApp.tsx` (~:128),
  `web/src/components/AlertBell.tsx` (share its data), `web/src/api/client.ts` (visit header check), `web/src/auth/AuthContext.tsx`
  (types), `web/src/pages/settings/SecuritySettings.tsx` (networks tick; the support line), `web/src/pages/settings/SecurityOverview.tsx`
  (the support line if it belongs there), `web/src/pages/settings/AccessReviewPage.tsx` and `accessReview.ts` (visits section),
  `web/src/pages/settings/activity.ts` (`ACTIONS` += `SupportVisitStarted`, `SupportVisitEnded`; `SOURCES` += `CWorks`),
  `web/src/locales/en.json`, `web/src/locales/ar.json`

**Interfaces:**
- Consumes: `/me.support`, `/me.supportVisits`, `/alerts.supportVisits`, `POST /auth/support/leave`, security overview
  `supportAccountId`, review `supportVisits` (Tasks 3, 6).
- Produces (pure, in `support.ts`): `supportStrip(support, t)` → `"You're in {client} as CWorks support ({name})"`;
  `supportBanner(names: string[], t)` → `null` for none, else `"CWorks support ({names joined by ', ' or Arabic '، '}) is working in your
  organization."`; `visitChanged(loaded: string | null, header: string | null): boolean` (true only when both are set and differ).
- Locale keys (EN and AR): `support.strip`, `support.leave` ("Leave"), `support.banner`, `support.settingsLine` ("CWorks support can open
  your organization to help you. Every visit and change is in your activity log."), `support.seeVisits` ("See visits"),
  `support.networksTick` ("I've checked that this list includes the client's office networks. If it doesn't, their office users can't
  sign in."), `support.reviewVisits` ("CWorks support visits"), `support.reviewNone` ("No visits in this period."),
  `activity.actions.SupportVisitStarted` ("CWorks support visit started"), `activity.actions.SupportVisitEnded` ("CWorks support visit
  ended"), `activity.sources.CWorks` ("CWorks").

Behaviour:
- The operator (when `me.support` is set) sees the strip with **Leave** on every page of the office app and the technician view; Leave
  posts, then `window.location.assign('/operator/clients/' + clientId)`. The client banner is not shown to them.
- Everyone else sees `SupportBanner` when names exist: office app from the alert bell's query data (same react-query key, no second
  poll), technician view from `/me.supportVisits`.
- `client.ts`: when a response carries `X-Support-Visit` and `visitChanged(loadedVisitId, header)` → `window.location.assign('/')`
  (Review Focus 1). The loaded id comes from `/me.support.visitId`.
- Settings › Security shows the support line; **See visits** links to the activity log filtered to the support account (the activity
  page's existing person filter parameter) when `supportAccountId` is set.
- The networks form shows the tick only in a visit and sends `confirmClientNetworks`.
- The access review page and its print view show the visits section.

- [ ] **Step 1: Write the failing tests** in `support.test.ts`: strip and banner text in English and, after `i18n.changeLanguage('ar')`,
  in Arabic with names unchanged and the Arabic comma; `supportBanner([])` is null; `visitChanged` truth table (null/equal/different). Add
  to `activity.test.ts` that the two actions and the `CWorks` source have labels in both languages; render `SecuritySettings`'s tick only
  when a support visit is passed.
- [ ] **Step 2:** `WT=$WT $H/cmx-web src/support src/pages/settings src/components`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the filter and `src/locales src/alignment`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.1): support strip, client banner and settings line`, then `BRANCH=feature/support-access
  $H/cmx-web-build`. Expected: build OK (fix and commit again if not).
- Note: the support account holds no role, so `/me.home` has no role cards and the web shows the Dashboard and every menu item its
  permissions allow. That is the intended answer (spec §10); check it in Task 10's visual pass, change nothing here.

### Task 9: Documentation, trust text and CHANGELOG

**Files:**
- Modify: `docs/CLIENT_CONSOLE.md` (new section **Opening a client** after "Operator roles"; the roles table: Support can open clients;
  the accepted consequences in spec §6.8; the browser's own client sign-in is replaced), `docs/SECURITY_AND_ACTIVITY.md` (**CWorks support
  visits**), the trust page text (`trust.*` keys in `web/src/locales/en.json` and `ar.json`, and the trust page component if a new
  paragraph needs placing: one paragraph saying CWorks staff can open a client's organization to help, every visit and change is shown to
  the client, and a visit needs CWorks' own two-step sign-in), `CHANGELOG.md` (`## [0.30.1] - 2026-12-02` with what is new and what the
  owner should know)
- Test: none new; `locales.test.ts` and `alignment.test.ts` stay green.

- [ ] **Step 1:** Write the docs from the code as built (names, texts, end reasons), not from the plan.
- [ ] **Step 2:** `WT=$WT $H/cmx-web src/locales src/alignment src/pages/trust` (the trust page's folder as named). Expected: PASS.
- [ ] **Step 3:** Commit `docs(0.30.1): support access in the console guide, activity guide, trust text and CHANGELOG`.

### Task 10: Full gate, final review and visual check (controller)

**Files:** none in the repo; screenshots to Drive `01 CMMS/1000 CMX/CMX 0.30.1 support access screenshots/`.

- [ ] **Step 1:** `WT=$WT BRANCH=feature/support-access bash $H/gate.sh`; read `$H/gate.log`. Expected: every exit 0 and OK line; server and
  web counts above R1.
- [ ] **Step 2:** Whole-branch review (most capable model) against the spec and this plan; one fix wave; a scoped re-review.
- [ ] **Step 3:** Local stack on this branch (`$H/cmx-web-build`, Docker stack): sign in to the console with a local test operator (test
  credentials from the project's own seed or created for the local stack; never the owner's), open a local test client, check in English,
  Arabic and at 375 px: the dialog, the strip and Leave, a second browser profile as the client's person seeing the banner, the Visits list,
  the Settings line, the networks tick, the access review section, the activity labels. Record fixes as rulings; fix with tests; re-run the
  affected tests; commit `fix(0.30.1): visual check fixes`.
- [ ] **Step 4:** Re-run the gate if anything changed. Expected as Step 1.

### Task 11: Release and deploy (owner's go-ahead of 1 Dec, for 0.30.1 only)

- [ ] **Step 1:** Rebase onto local main if it moved; re-gate if it did.
- [ ] **Step 2:** Merge `feature/support-access` into local main with `--no-ff`; check the merged tree equals the gated branch head; with
  GitHub Desktop closed, run `RELEASE_DRIVE_DIR="<Drive 01 CMMS/1000 CMX/00 Development>" scripts/release.sh 0.30.1`; expected: the release
  commit, APK and notes in Drive `00 Development/Releases/v0.30.1`.
- [ ] **Step 3:** Fast-forward `~/Documents/GitHub/CMMSX` from `~/Projects/CMMSX` main and push with GitHub Desktop. Watch CI and "Deploy to
  AWS" in the signed-in GitHub tab until both finish; on a failure, diagnose, fix on main with a test, re-run the affected tests and push
  again.
- [ ] **Step 4:** Confirm `https://cmx.cworks.com.eg/api/health` reports release 0.30.1; fetch tag `v0.30.1` into both copies.
- [ ] **Step 5:** Report what is live and what waits for the owner (approving the trust text with the support paragraph; trying Open
  client once on a throwaway client in production; no password is typed by Claude).
