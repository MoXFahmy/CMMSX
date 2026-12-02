# CMX 0.30.2 CWorks Support Access Polish Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close 0.30.1's follow-ups. An old tab or phone never saves under a different person. A failed or dead support visit ends at
once. A visit keeps its own language. The console is always English. Visits get no test e-mail. System e-mails drop the settings line.
The review minors worth fixing are fixed.

**Architecture:** The server guard (`SupportVisitGuard`) gets a second header, `X-Expected-User`, which the office web and the technician
view send with the person they loaded. Visits end where the evidence appears: a `try/catch` around the support session start in Open
client, a post-commit hook in `Subscriptions.ApplyAsync`, and an end before refusing in `Sessions.ValidateAsync`. A fresh re-read stops
a stale cache from ending a live visit. A visit's language is a column on `SupportVisits`, read and written by `/api/auth/me` on a
support session. The rest are small edits to the web, the e-mail templates and the tests.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, xUnit + `SkippableFact` + `ApiFixture`, React 19 + Mantine 8 +
react-query + Vitest (no DOM, `renderHtml` from `@/test/render`).

**Spec:** `docs/superpowers/specs/2026-12-02-support-polish-0.30.2-design.md` (approved 2 Dec 2026). "Item N" means the spec's section
"The design, item by item" §N; "minors" means its triage table. Read the spec before any task. Plan against main `1294c47` (tag `v0.30.1`).

## Global Constraints

- Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/support-polish`, branch `feature/support-polish`. Helpers in
  `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`. Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>"`.
  Migration: `WT=$WT $H/cmx-ef <Name>`. Web tests: `WT=$WT $H/cmx-web <filter>`. Web build: commit first, then
  `BRANCH=feature/support-polish $H/cmx-web-build`. Never run `npm` on the Mac. **Run one SQL-backed command at a time.** Implementers
  run only filtered tests; the full suites are the controller's, run in halves (A–L, M–Z by `FullyQualifiedName`) with xUnit
  MaxParallelThreads 2–3. If tests stall, drop only leftover `CmmsTest_%` databases.
- Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. **No merge, push, release or deploy without the
  owner's explicit word** (Task 12 waits for it).
- Never print, log or commit the database password, signing key, master key, tokens, TOTP secrets, recovery codes or visitors' IP
  addresses. Logs carry ids only. Keep the owner's e-mail out of code and docs. Refer to Drive as "Drive `01 CMMS/1000 CMX`".
- 0.30.1 owner decisions D1–D5 are unchanged (always allowed, full access, Owners and Support, identity actions, one hidden account per
  organization). Item 5's "On the visit" and release shape A are the owner's.
- Exact values:
  - Request header **`X-Expected-User`** (server constant `SupportVisitGuard.ExpectedUserHeader`, web `EXPECTED_USER_HEADER`). A mismatch
    gets the existing answer: 409, code **`visit-changed`**, title **"This tab belongs to another sign-in. It will reload."**
  - Reload targets: office web **`/`** (as today), technician view **`/tech/`**.
  - End reason **`SupportVisitEnds.OpenFailed = "OpenFailed"`**, console label **"Open didn't finish"**.
  - Test e-mail refusal (400): **"CWorks support has no e-mail address to send a test to. Ask one of the organization's administrators to
    send it."**
  - The settings line removed from system e-mails: **"Change your e-mail settings in CMX."**
  - `SupportVisit.Language`: nullable, `MaxLength(5)` like `AppUser.Language`. Migration name **`SupportPolish0302`**.
- Server text for clients goes through `Translator.T(...)`, with Arabic in `server/FourC.Cmms.Api/Localization/ar.json` (the keys are
  the English text). Web strings go in `web/src/locales/en.json` and `ar.json`. The console (`/operator`) stays English only.
  `ArabicCoverageTests`, `locales.test.ts` and `alignment.test.ts` must stay green.
- Server tests are `[SkippableFact]`/`[SkippableTheory]` beginning `Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration
  tests.");`. They use `Loop.cs` (`OrgAsync`, `UserAsync`, `Ok`, `Bad`, `DbAsync`, `RowsAsync`), `OperatorAuthTests` (`OperatorAsync`,
  `SignedInAsync`), and the helpers already in each support test class (e.g. `SupportVisitEndTests.InsideAsync`, `VisitAsync`,
  `EndLinesAsync`, `ClientEndLinesAsync`, `SetConsoleAsync`, `CloseStaleAsync`, `AssertEndedAsync`, `AssertRefusedAsync`).
- These guard tests must stay green: `AuditScopeTests`, `NameColumnTests`, `SignInPathGuardTests`, `GuardFilterLiftTests`,
  `ArabicCoverageTests`. Keep `FourC.Cmms.Api`'s `AssemblyVersion` pinned to 1.0.0.0.
- The controller records rulings made during the build in Drive `01 CMMS/1000 CMX/00 Development/CMX 0.30.2 decisions made during the
  build.md` (R1…, each with "cost if wrong").

## Review Focus

1. **The same person signs in again in another tab** (a new session, the same person). Nothing may reload: `X-Expected-User` names the
   person, not the session. Test in Task 1 (`Same_person_new_session_passes`).
2. **A shared phone with changes queued.** Person A queues a change offline, then B signs in on the phone. A's change must neither go out
   as B nor be lost: 409 `visit-changed` on a queued change maps to `otherUser` (kept, loop stops). Tests in Task 2; visual check in Task 11.
3. **A header value that isn't a person id** (empty, garbage, another organization's id). An empty value counts as absent (passes, as
   ASP.NET treats an empty header). Any other value that isn't the cookie's person id is refused with 409. Test in Task 1.
4. **The operator closes the console tab while Open client is running** (the request is cancelled after the visit is saved). The visit must
   end with `OpenFailed`, not stay open with no session. Test in Task 3 (the cancellation case).
5. **A suspension whose visit-ending hook fails** (database blip after the commit). The suspension stands. The visit ends at its
   session's next request (`ValidateAsync`), or within the hour. Test in Task 4 (`A_signed_out_support_session_ends_its_visit`, which
   simulates the missed hook).

---

### Task 0: Baseline

**Files:** none changed.

- [ ] **Step 1:** Confirm `$WT` is on `feature/support-polish` with only the spec commits on top of main `1294c47`
  (`git -C $WT log --oneline -4`).
- [ ] **Step 2:** `WT=$WT BRANCH=feature/support-polish bash $H/gate.sh` (server in halves A–L, M–Z); read `$H/gate.log`. Expected:
  `SERVER_EXIT=0`, `WEB_EXIT=0`, `BASH-N-OK`, `SHELLCHECK-OK`, `ACTIONLINT-OK`, security check passing. Record the server and web counts
  as R1.

### Task 1: The guard checks the person too (server), and the stale comments

Items 1 and 2 (server). Minor: `Check` doc comment.

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/Support/SupportVisitGuard.cs`, `server/FourC.Cmms.Api/Features/Support/SupportVisits.cs`
  (`VisitHeader` summary ~:25-29, `Check` doc comment), `server/FourC.Cmms.Api/Infrastructure/Sessions.cs` (comment in
  `SupportAllowsAsync` ~:177-178)
- Test: `server/FourC.Cmms.Tests/SupportVisitGuardTests.cs`

**Interfaces (Produces):** `public const string ExpectedUserHeader = "X-Expected-User";` on `SupportVisitGuard`. `Refuses` keeps the
same exemptions (non-`/api`, `/api/operator`, anonymous, no tenant claim). It refuses when `X-Expected-Visit` mismatches (as today) or
when `X-Expected-User` is non-empty and is not `ClaimTypes.NameIdentifier`, compared as text, case-insensitive.

- [ ] **Step 1: Write the failing tests** in `SupportVisitGuardTests` (an ordinary person `org.Admin` unless stated):
  - `Another_persons_tab_is_refused`: `X-Expected-User: <another user's id>` → 409, `code == "visit-changed"`, title as in Global Constraints.
  - `The_persons_own_id_passes`: own id → 200.
  - `Same_person_new_session_passes`: sign in the same person a second time (a new cookie); the second client sends the id it got from
    `/api/auth/me` → 200 (Review Focus 1).
  - `Empty_or_garbage_user_header`: `""` → 200; `"not-a-guid"` → 409 (Review Focus 3).
  - `Both_headers_are_checked`: right visit (`none`) + wrong user → 409; right user + wrong visit → 409; both right → 200.
  - `A_visit_names_the_support_account`: in a visit, `X-Expected-Visit: <visit id>` + `X-Expected-User: <support account id>` → 200;
    the same visit header with the operator's own console id as user → 409.
  - Extend `No_header_passes_for_both` and `The_console_is_not_checked` to send `X-Expected-User` too (console with a wrong id → 200).
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportVisitGuardTests"`. Expected: FAIL (the new constant is missing, mismatches pass).
- [ ] **Step 3:** Add the header check to `Refuses`. Rewrite the three comments as item 1 says: the response header names the visit for
  diagnosis and tests only, the web doesn't read it, and an old tab is stopped by this guard before anything runs. `Check` notes that a
  visit skips the client's network rule entirely, including "can't tell".
- [ ] **Step 4:** Run the same filter, then `FullyQualifiedName~SupportVisitTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.2): the old-tab guard checks the person too`.

### Task 2: Old tabs send the person (office web and technician view)

Item 2 (web), plus the strip minors (Task 8 of 0.30.1).

**Files:**
- Modify: `web/src/support.ts`, `web/src/api/client.ts`, `web/src/auth/AuthContext.tsx`, `web/src/tech/api.ts`, `web/src/tech/useTech.tsx`
  (where `confirmUser` ~:116, ~:202 and `forgetUser` ~:274 are called), `web/src/components/SupportStrip.tsx`,
  `web/src/components/AppLayout.tsx` (~:172)
- Create: `web/src/components/SupportLine.tsx`
- Test: `web/src/support.test.ts`, `web/src/tech/api.test.ts`, `web/src/components/SupportLine.test.tsx`

**Interfaces:**
- Consumes: the server header from Task 1.
- Produces in `support.ts` (these replace `setLoadedVisit`, `loadedVisitOf` and `expectedVisit`, which are removed):
  `EXPECTED_USER_HEADER = 'X-Expected-User'`;
  `type Loaded = { userId: string; visitId: string | null }`;
  `setLoaded(l: Loaded | undefined): void`;
  `loadedOf(me: { user: { id: string }; support?: Support | null } | null | undefined): Loaded | undefined`;
  `expectedHeaders(): Record<string, string>`, which is `{}` before `/auth/me` and otherwise both headers (`X-Expected-Visit` = visit id or
  `none`).
- Produces in `tech/api.ts`: `setTechUser(id: string | undefined): void`. `call(path, init, timeoutMs, opts?: { user?: string | null;
  reloadOnChanged?: boolean })`: `user` defaults to the value from `setTechUser`, and `null` sends no header. When the answer is 409
  `visit-changed` and `reloadOnChanged !== false`, it calls `window.location.assign('/tech/')` and throws `Offline` (the page is
  reloading).
- Produces in `SupportStrip.tsx`: `leaveVisit(support: Support, deps?: { post: typeof post; assign: (url: string) => void }):
  Promise<void>` (what Leave does, testable). `SupportLine({ support, names })`: the strip when `support` is set, otherwise the banner
  (AppLayout uses it).

- [ ] **Step 1: Write the failing tests:**
  - `support.test.ts` (update the 0.30.1 cases to the new names): no headers before `setLoaded`; after `setLoaded({ userId: 'u1',
    visitId: null })` a client call sends `X-Expected-Visit: none` and `X-Expected-User: u1`; with a visit, both; nothing on an
    `/operator` path; `setLoaded(undefined)` → none again; a 409 `visit-changed` still assigns `/`.
  - `tech/api.test.ts`: after `setTechUser('u1')`, `fetchBundle` sends `X-Expected-User: u1`; `fetchMe` sends none; `sendChange(change({
    userId: 'u2' }))` sends `u2`; `sendChange` answered 409 `{ code: 'visit-changed' }` → `{ kind: 'otherUser' }` and no reload; `fetchBundle`
    answered 409 `visit-changed` → `window.location.assign('/tech/')` and rejects with `Offline`; `setTechUser(undefined)` → no header. Stub
    `window` the way `support.test.ts` does (`browser()`).
  - `SupportLine.test.tsx`: with `support` set, the strip text and Leave show and the banner text doesn't; without it, the banner shows.
    `leaveVisit` with a stubbed `post` returning `{ clientId: 'c2' }` assigns `/operator/clients/c2`; returning `{ clientId: '' }` falls back
    to `support.clientId`.
- [ ] **Step 2:** `WT=$WT $H/cmx-web src/support src/tech/api src/components/SupportLine`. Expected: FAIL.
- [ ] **Step 3:** Implement. `AuthContext` calls `setLoaded(loadedOf(m))` where it called `setLoadedVisit`, and `setLoaded(undefined)` on
  failure and on `cmms:unauthorized`. Log out (`AppLayout` ~:93, `NetworkRefusedPage` ~:19) and the sign-in page (`AuthPages`, on mount)
  also call `setLoaded(undefined)`. Otherwise, after Log out and a sign-in as someone else in the same tab, the first `/auth/me` would
  carry the old person and reload for nothing (an anti-goal). `client.ts` sets every entry of `expectedHeaders()` unless the path starts
  with `/operator`.
  `useTech` calls `setTechUser(await getMeta('userId'))` before the first request at start-up, `setTechUser(me.userId)` after each
  `confirmUser`, and `setTechUser(undefined)` after `forgetUser`.
- [ ] **Step 4:** `WT=$WT $H/cmx-web src/support src/tech src/components`. Expected: PASS (the outbox tests unchanged).
- [ ] **Step 5:** Commit `feat(0.30.2): tabs and the technician view send the person they loaded`.

### Task 3: A failed Open client ends its visit

Item 3.

**Files:**
- Modify: `server/FourC.Cmms.Core/Platform/SupportVisit.cs` (`SupportVisitEnds`), `server/FourC.Cmms.Api/Features/Support/SupportVisits.cs`,
  `server/FourC.Cmms.Api/Features/Console/ConsoleClientEndpoints.cs` (`OpenAsync` ~:579), `web/src/operator/ClientPage.tsx` (`visitEnd` ~:220)
- Test: `server/FourC.Cmms.Tests/SupportVisitTests.cs`, `web/src/operator/supportOpen.test.tsx`

**Interfaces (Produces):** `SupportVisitEnds.OpenFailed = "OpenFailed"`.
`SupportVisits.OpenOrEndAsync(IServiceProvider sp, IMemoryCache cache, Guid visitId, Func<Task> open): Task` runs `open`. On any
exception, `OperationCanceledException` included, it ends visit `visitId` through `EndAsync` with `OpenFailed`. That end runs on a new
platform context (`new CmmsDbContext(options, new FixedTenantContext(null))`) with `CancellationToken.None`. A failure of that end is
logged (`SupportVisitOpenEndFailed {VisitId}`); then the first error is rethrown (`throw;`).

- [ ] **Step 1: Write the failing tests:**
  - `SupportVisitTests.A_failed_start_ends_the_visit` (Theory: `InvalidOperationException`, `OperationCanceledException`): open a client
    normally, then call `OpenOrEndAsync(fx.Factory.Services, cache, visitId, () => throw …)` → it throws the same type; the visit has
    `EndedHow == "OpenFailed"`; the client log has `SupportVisitEnded` and the operator log `ClientVisitEnded`; the visit's user session
    is revoked; no open visit is left for that client (Review Focus 4).
  - `supportOpen.test.tsx`: `visitEnd('OpenFailed') === "Open didn't finish"`.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportVisitTests"` and `WT=$WT $H/cmx-web src/operator/supportOpen`. Expected: FAIL.
- [ ] **Step 3:** Add the constant, the helper and the label. In `OpenAsync`, wrap `SignInGate.StartSupportVisitAsync(http, account,
  visit, ct)` in `OpenOrEndAsync`; the notice stays after it, unchanged.
- [ ] **Step 4:** Run both filters again. Expected: PASS.
- [ ] **Step 5:** Commit `fix(0.30.2): a failed Open client ends its visit`.

### Task 4: Dead visits end at once

Item 4, plus these minors: the 30-minute bug, hook failures logged, the `ClientUnavailable` request path.

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/Subscriptions/Subscriptions.cs` (`ApplyAsync`), `server/FourC.Cmms.Api/Infrastructure/Sessions.cs`
  (`ValidateAsync` ~:236, `SupportAllowsAsync`), `server/FourC.Cmms.Api/Features/Console/ConsoleOperatorEndpoints.cs` (deactivate
  ~:406, reset ~:478)
- Test: `server/FourC.Cmms.Tests/SupportVisitEndTests.cs`

**Interfaces:**
- Consumes: `SupportVisits.EndAsync`, `Checks`, `Check.StaleEnd`, `Check.ConsoleUsable`, `SupportVisitEnds.ClientUnavailable`.
- Produces: nothing new for other tasks. The rules:
  1. `ApplyAsync`: the transaction also reports whether it moved the client from below `Suspended` to `Suspended` or above. After it
     commits, it ends the client's open visits (`db.SupportVisits.IgnoreQueryFilters().Where(v => v.TenantId == tenantId)`) with
     `ClientUnavailable`. A failure is caught and logged (`SupportVisitEndFailed {TenantId}`), and the state change stands.
  2. `ValidateAsync`: when the cached state is not active and `state.Support` is a visit, it re-reads that visit's `Check` from the database.
     If the visit is still open and `StaleEnd(now)` is not null, it ends the visit with that reason. Then it refuses as today. A null
     `StaleEnd` refuses without ending.
  3. `SupportAllowsAsync`: before ending for `!visit.ConsoleUsable(now)`, it re-reads the `Check` from the database. When the fresh check
     is usable, it drops the cache entry (`cache.Remove(CacheKey(sid))`) and goes on with the fresh check.
  4. The deactivate and reset hooks catch and log a failure of `EndVisitsAsync` (`SupportVisitEndFailed {OperatorId}`) and still answer
     the committed result.

- [ ] **Step 1: Write the failing tests:**
  - `Suspension_ends_visits_at_once` (replaces `Suspension_mid_visit_ends_it`): open, suspend from the console. The visit is
    `ClientUnavailable`, with `SupportVisitEnded` in the client log, before any `CloseStaleAsync`; the client call → 401; a
    `CloseStaleAsync` afterwards ends 0.
  - `A_signed_out_support_session_ends_its_visit`: open; in the database, revoke the visit's user session and set the tenant to
    `Suspended` with `IsActive = false` (a missed hook); clear the cache; client call → 401 and the visit is already `ClientUnavailable`
    without `CloseStaleAsync` (Review Focus 5).
  - `Console_use_after_the_cache_filled_keeps_the_visit`: set the console `LastSeenAt` to now − 29 min 57 s with `SetConsoleAsync`. A
    background client call (`X-Background: 1`) fills the cache. Write the console `LastSeenAt` = now straight to the database
    (`ExecuteUpdateAsync`, cache untouched), wait 4 s, then make a client call → 200, and the visit is still open.
  - `A_deleting_client_gets_no_end_line_of_its_own`: keep its assertion. Suspension now ends the visit itself, so add the open visit row
    directly after the deletion has started. That keeps `EndAsync`'s deleting branch covered.
  - Rule 4 (a hook failing after its commit) has no automated test: forcing that failure would need a fault hook in production code.
    The task reviewer checks the `try/catch` and the log line instead.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportVisitEndTests"`. Expected: FAIL on the first three.
- [ ] **Step 3:** Implement rules 1–4.
- [ ] **Step 4:** Run the same filter, then `FullyQualifiedName~SubscriptionTests|FullyQualifiedName~SubscriptionReminderTests|FullyQualifiedName~OperatorAuthTests|FullyQualifiedName~SessionLimitTests`
  (use the class names as they appear in the repo). Expected: PASS.
- [ ] **Step 5:** Commit `fix(0.30.2): suspended or signed-out visits end at once; a stale cache no longer ends a live visit`.

### Task 5: A visit keeps its own language

Item 5.

**Files:**
- Modify: `server/FourC.Cmms.Core/Platform/SupportVisit.cs`, `server/FourC.Cmms.Core/Data/CmmsDbContext.cs` (if the length is mapped
  there), `server/FourC.Cmms.Api/Features/AuthEndpoints.cs` (`GET /me` ~:371, `PUT /me/language` ~:405)
- Create: `server/FourC.Cmms.Core/Data/Migrations/<timestamp>_SupportPolish0302.cs` (generated)
- Test: `server/FourC.Cmms.Tests/SupportVisitTests.cs`

**Interfaces (Produces):** `SupportVisit.Language` (`string?`, max 5). On a support request (`SupportVisits.Of(http)` is not null),
`PUT /me/language` writes the visit's row (null goes back to the default). `GET /me` reports `Language = Languages.Effective(visit.Language,
tenant.Settings.DefaultLanguage)` and `LanguageChoice = visit.Language`. Everyone else is unchanged.

- [ ] **Step 1: Write the failing tests** in `SupportVisitTests`:
  - `Visit_language_stays_on_the_visit`: in a visit, `PUT /api/auth/me/language { language: "ar" }` → 200; the visit row's `Language ==
    "ar"`; the support account's `Language` is null; `GET /api/auth/me` → `user.language == "ar"`, `user.languageChoice == "ar"`;
    `{ language: null }` → back to the organization default, `languageChoice` null.
  - `A_new_visit_opens_in_the_default`: after the above, Leave and open again (and separately a second operator opens) → `user.language`
    is the organization default.
  - `People_keep_their_own_language`: an ordinary person's `PUT` still writes their account (`AppUser.Language`).
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportVisitTests"`. Expected: FAIL (compile error).
- [ ] **Step 3:** Add the property, run `WT=$WT $H/cmx-ef SupportPolish0302`, and add to its `Up` (after the column):
  `migrationBuilder.Sql("UPDATE [AspNetUsers] SET [Language] = NULL WHERE [IsSupportAccount] = 1;");` (designer's call 7). Read the
  migration: it adds one nullable column and runs that one update, nothing else. (The test databases are built empty, so no test can see
  that update clear anything. Reading the migration here is the check, and the visual check's restored stack runs it on real rows.) Then
  change the two endpoints.
- [ ] **Step 4:** Run the same filter, then `FullyQualifiedName~LanguageTests|FullyQualifiedName~AuditScopeTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.2): a visit's language stays with the visit`.

### Task 6: The console is English, left to right

Item 6.

**Files:**
- Modify: `web/src/language.ts`, `web/src/main.tsx` (~:34-46), `web/src/auth/AuthContext.tsx` (~:44), `web/src/operator/OperatorApp.tsx`
- Test: `web/src/language.test.ts` (create if missing)

**Interfaces (Produces):** `isConsolePath(pathname: string): boolean` (`/operator` or below). `startLanguage(pathname: string): Language`
is `'en'` on a console path, otherwise `savedLanguage()`. `applyLanguage(code, opts?: { remember?: boolean })`, where
`remember: false` leaves `cmx.language` untouched (the default stays `true`).

- [ ] **Step 1: Write the failing tests** in `language.test.ts` (stub `localStorage` and `document` as the existing tests do):
  `startLanguage('/operator/clients/x')` is `'en'` with `cmx.language = 'ar'` stored; `startLanguage('/')` is `'ar'`;
  `applyLanguage('en', { remember: false })` leaves the stored `'ar'`, while the plain `applyLanguage('en')` stores `'en'`;
  `isConsolePath('/operatorx')` is false.
- [ ] **Step 2:** `WT=$WT $H/cmx-web src/language`. Expected: FAIL.
- [ ] **Step 3:** Implement. `main.tsx` uses `startLanguage(window.location.pathname)`, with `remember: false` on a console path.
  `AuthContext` skips applying the account language when `isConsolePath(window.location.pathname)`. `OperatorApp` calls, on mount,
  `applyLanguage('en', { remember: false })` and Mantine's `useDirection().setDirection('ltr')`.
- [ ] **Step 4:** `WT=$WT $H/cmx-web src/language src/operator src/auth`. Expected: PASS.
- [ ] **Step 5:** Commit `fix(0.30.2): the console is always English, left to right`.

### Task 7: No test e-mail in a visit, and the support rule tests

Item 7, plus these minors: devices sign-out uses the real session; import statuses Starting and Stopping.

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/EmailEndpoints.cs` (`POST /test` ~:29), `server/FourC.Cmms.Api/Features/Support/SupportVisits.cs`
  (the message constant), `server/FourC.Cmms.Api/Localization/ar.json`, `web/src/pages/settings/NotificationSettings.tsx` (~:50)
- Test: `server/FourC.Cmms.Tests/SupportRulesTests.cs`, `server/FourC.Cmms.Tests/SupportHiddenTests.cs`,
  `web/src/pages/settings/notificationSettings.test.ts` (create)

**Interfaces (Produces):** `SupportVisits.NoTestEmail` (the exact refusal text). `canSendTestEmail(me: { support?: unknown } | null |
undefined): boolean`, exported from `NotificationSettings.tsx`, which is false when `me.support` is set.

- [ ] **Step 1: Write the failing tests:**
  - `SupportRulesTests.No_test_email_in_a_visit`: in a visit, `POST /api/email/test` → 400 with the exact text as title; no new
    `OutboundEmails` row. An ordinary administrator still gets 200.
  - `SupportRulesTests.Import_running_is_look_only` becomes a Theory over `Queued`, `Starting`, `Running` and `Stopping` (same assertions).
  - `SupportHiddenTests.User_endpoints_answer_not_found`: create a real session for the support account and use its id in the
    `/devices/{id}/sign-out` call (still 404), replacing the random id.
  - `notificationSettings.test.ts`: `canSendTestEmail({ support: { visitId: 'v' } })` is false; `canSendTestEmail({ support: null })`
    is true.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~SupportRulesTests|FullyQualifiedName~SupportHiddenTests"` and
  `WT=$WT $H/cmx-web src/pages/settings/notificationSettings`. Expected: FAIL on the new cases.
- [ ] **Step 3:** The endpoint takes `HttpContext http` and throws `DomainException(SupportVisits.NoTestEmail)` when
  `SupportVisits.Of(http)` is not null. Add the Arabic entry. The page hides the button unless `canSendTestEmail(me)` (from `useAuth`).
- [ ] **Step 4:** Run both filters, then `FullyQualifiedName~ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5:** Commit `fix(0.30.2): no test e-mail in a support visit`.

### Task 8: System e-mails drop the settings line; the support e-mail

Item 8, plus these minors: `timeZone` required, the paragraph translated once, a negative recipient test, the operator-inactive case.

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/EmailTemplates.cs` (`Layout` ~:405 and the nine templates), the five callers that pass
  `platform: true`, `server/FourC.Cmms.Api/Features/Support/SupportNotice.cs` (passes the time zone)
- Test: `server/FourC.Cmms.Tests/EmailFooterTests.cs` (create, database-free), `server/FourC.Cmms.Tests/SubscriptionReminderTests.cs`
  (~:72, ~:117), `server/FourC.Cmms.Tests/SupportNoticeTests.cs`

**Interfaces (Produces):** `Layout`'s `bool platform = false` is renamed `bool system = false` (documented as "an e-mail nobody can turn
off: CWorks' own platform e-mails and the client's system e-mails; no settings line"). All five `platform: true` callers become
`system: true`. Add `bool paragraphTranslated = false`: when true, `Layout` skips `Translator.T(paragraph)`. These nine templates pass
`system: true`: `ConfirmSignUp`, `Invitation`, `PasswordReset`, `TwoStepChanged`, `SignInAlert`, `AccessReviewDue`,
`MonthlyExportReady`, `SubscriptionReminder`, `SupportVisitStarted`. `SupportVisitStarted(string org, string operatorName,
DateTimeOffset at, string? reason, string? timeZone)` has no default, and it passes `paragraphTranslated: true`.

- [ ] **Step 1: Write the failing tests:**
  - `EmailFooterTests.System_emails_have_no_settings_line` (Theory over the nine, built with sample values): neither `Text` nor `Html`
    contains "Change your e-mail settings in CMX.", and both still contain the organization name.
  - `EmailFooterTests.Ordinary_emails_keep_it`: `Assigned(...)` contains the line.
  - `SubscriptionReminderTests` ~:72 and ~:117: flip to `DoesNotContain`.
  - `SupportNoticeTests.Only_people_get_the_support_email`: the organization has an administrator, a service account, an inactive
    administrator and an anonymised administrator (the support account exists after the open). After the open, the outbox row for
    `support.visit` goes only to the active administrator.
  - `SupportNoticeTests.Only_live_visits_are_named`: add a visit whose operator is set `IsActive = false` in the database; it is not named.
- [ ] **Step 2:** `WT=$WT $H/cmx-test "FullyQualifiedName~EmailFooterTests|FullyQualifiedName~SubscriptionReminderTests|FullyQualifiedName~SupportNoticeTests"`.
  Expected: FAIL.
- [ ] **Step 3:** Implement. `Email_in_arabic` must still pass: each Arabic line is translated once, in the template.
- [ ] **Step 4:** Run the same filter, then `FullyQualifiedName~EmailTemplate|FullyQualifiedName~EmailOutbox|FullyQualifiedName~ArabicCoverageTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `fix(0.30.2): system e-mails drop the settings line; support e-mail tidy-ups`.

### Task 9: Documentation and CHANGELOG

**Files:** `CHANGELOG.md` (0.30.2 section), `docs/CLIENT_CONSOLE.md` ("Opening a client"), `docs/SECURITY_AND_ACTIVITY.md` (old tabs
person by person; quote the unconfirmed sign-up refusal; split the long bullet at ~:316-318), `docs/TECHNICIAN_APP.md`.

- [ ] **Step 1:** Write from the code as built (names, texts, end reasons), following the spec's "Docs and release". The CHANGELOG says
  phones get the technician-view change with the deploy and need nothing installed.
- [ ] **Step 2:** `WT=$WT $H/cmx-web src/locales src/alignment`. Expected: PASS.
- [ ] **Step 3:** Commit `docs(0.30.2): support polish in the guides and CHANGELOG`.

### Task 10: Full gate and final review (controller)

- [ ] **Step 1:** `WT=$WT BRANCH=feature/support-polish bash $H/gate.sh` (server in halves); read `$H/gate.log`. Expected: every exit 0
  and every OK line; the server and web counts above R1. Run CI's exact Release build and the database-free test classes.
- [ ] **Step 2:** A whole-branch review on the most capable model, against the spec and this plan. Then one fix wave and a scoped re-review.

### Task 11: Visual check (controller)

**Files:** none in the repo; screenshots go to Drive `01 CMMS/1000 CMX/00 Development/CMX 0.30.2 support polish screenshots/`.

- [ ] **Step 1:** Run the local stack on this branch (`$H/cmx-web-build`, Docker stack) with a local test operator and a local test client
  (test credentials from the project's seed, or created for the local stack; never the owner's). Check the spec's "Visual check" list:
  - a visit switched to Arabic stays Arabic across a reload, and a second operator's visit opens in the default;
  - the console is English and left to right after an Arabic visit;
  - Settings › Notifications in a visit has no test button;
  - the support e-mail in Mailpit has no settings line;
  - two tabs, then a sign-in as another person in one: the other tab reloads at its next action;
  - `/tech/` in desktop Chrome: a change queued offline as A, then B signs in in another tab → A's change stays queued and the view
    reloads onto B.
- [ ] **Step 2:** Record each fix as a ruling, fix it with a test, re-run the affected tests, and commit `fix(0.30.2): visual check
  fixes`. Re-run the gate if anything changed.

### Task 12: Release and deploy (only on the owner's explicit word)

- [ ] **Step 1:** Ask the owner. Without a clear yes, stop here and report the branch head and the gate result.
- [ ] **Step 2:** Rebase onto local main if it moved, and re-gate if it did. Merge `feature/support-polish` into local main with
  `--no-ff`, and check the merged tree equals the gated head. With GitHub Desktop closed, run
  `RELEASE_DRIVE_DIR="<Drive 01 CMMS/1000 CMX/00 Development>" scripts/release.sh 0.30.2`. Expected: the release commit, plus the APK and
  notes in `00 Development/Releases/v0.30.2`.
- [ ] **Step 3:** Fast-forward `~/Documents/GitHub/CMMSX` from `~/Projects/CMMSX` main and push with GitHub Desktop. Watch CI and
  "Deploy to AWS" until both finish. On a failure, diagnose, fix on main with a test, and push again.
- [ ] **Step 4:** Confirm `https://cmx.cworks.com.eg/api/health` reports 0.30.2, and fetch tag `v0.30.2` into both copies.
- [ ] **Step 5:** Report what is live and what the owner checks: the phone check (an offline change goes out when signal returns;
  switching people on one phone keeps the first person's queued change), and Open client once on a throwaway client.
