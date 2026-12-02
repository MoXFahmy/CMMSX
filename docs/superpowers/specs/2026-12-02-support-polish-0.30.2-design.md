# CMX 0.30.2: CWorks support access, polish (design)

Status: written 2 Dec 2026 on branch `feature/support-polish` (cut from main `1294c47`, tag `v0.30.1`). Owner decisions are marked **(owner)**; everything else is the designer's call, open to correction.

## Why

0.30.1 ("CWorks support access", live 2 Dec 2026) lets console operators open a client's organization as its hidden "CWorks support" account. Its build left eight follow-ups and a list of review minors (Drive `1000 CMX/00 Development/CMX 0.30.1 decisions made during the build.md`). 0.30.2 closes them in one patch before 0.31.0 (Ask CMX), so the next feature starts from a clean support feature. Success: no tab can save into an organization it didn't load, no visit shows as open after it can no longer be used, nothing a visit does leaks into the next operator's visit, and the small wrong messages are gone.

## Goals

1. The two comments made stale by the old-tab guard tell the truth.
2. An old tab never saves under a different person, not only across support visits (ordinary sign-in to ordinary sign-in too), in the office web and the technician view.
3. A failed Open client never leaves an open visit with no session.
4. A visit whose client is suspended, or whose session was signed out, ends at once instead of within the hour.
5. The language an operator picks in a visit stays with that visit **(owner: "On the visit")**.
6. The console is always English, left to right, whatever language the browser last used in the client app.
7. "Send me a test e-mail" is not offered in a visit, and the server refuses it there.
8. System e-mails (the ones e-mail settings can't turn off) no longer say "Change your e-mail settings in CMX."
9. The review minors worth fixing are fixed (triage below), including one real bug: a live visit can be ended near the 30-minute mark.

## Non-goals

- No change to owner decisions D1–D5 of 0.30.1 (always allowed, full access, Owners and Support, identity actions, one hidden account per organization).
- No new features for support (no look-only mode, no client consent, no per-operator accounts).
- No change for API keys or any other caller that sends no header: a request without the new header is not checked, as today. (The Android app is not such a caller: it is a shell around the cloud's technician view, `mobile/capacitor.config.ts` `server.url` → `/tech/`, so phones get item 2 with the deploy, nothing to install. 0.30.1's note that "the Android app sends no header", ruling R22, was already inaccurate: its full-app pages have sent `X-Expected-Visit` since 0.30.1.)
- No rework of the deferred minors marked "leave" below.

## Anti-goals (a failure even if it technically works)

- A guard that reloads tabs that did nothing wrong (the same person signing in again, the technician app switching people the way it already does).
- A fix that loses a technician's queued change or sends it under someone else.
- Anything that shows the client the support account's internal address, or an operator's address.
- A behaviour change for tabs still running the 0.30.1 page during the rollout (they must keep today's protection).

## Constraints

- Owner rules: no merge, push or release without the owner's explicit word; never print database passwords; keep the owner's e-mail out of code and docs; commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- One version number for cloud and Android (`VERSION` → 0.30.2, `scripts/release.sh 0.30.2`, APK and notes to Drive `00 Development/Releases/v0.30.2`).
- Test runs: one SQL-backed test command at a time; full server suite in halves (A–L, M–Z) with xUnit MaxParallelThreads 2–3; helpers in `~/Projects/cmx-helpers` always with `WT=<worktree>`; run CI's exact Release build before releasing; run the database-free test classes before any push.
- New server messages need their Arabic entries (Translator), new web strings in both `en.json` and `ar.json`.
- One small database change (item 5); EF migration, nullable column, no backfill needed.

## Approaches

**Release shape.** (A) one patch 0.30.2 with everything; (B) two patches, safety fixes first (items 2, 3, 4, the 30-minute bug) then polish; (C) fold into 0.31.0. **Picked: A (owner, "go ahead with your picks")** — the items share the same few files (support visits, sessions, the guard, e-mail templates), and a split costs a second full test gate (over an hour) and a second release. C mixes unrelated fixes into a large feature and leaves the 30-minute bug live longer.

**Item 2, how the tab says who it loaded.** (a) a second request header carrying the loaded person's id, beside the existing visit header; (b) replace `none` with the person's id in the existing header; (c) send the session id. **Picked: (a)** — additive and backward compatible; (b) gains nothing because 0.30.1 pages keep sending `none` during the rollout, so the server must accept it anyway, and it muddles visit ids and person ids in one value; (c) reloads a tab when the same person merely signs in again (a new session), which is the anti-goal.

**Item 4, where a dead visit is ended.** (a) only when its dead session next makes a request (the follow-up as written); (b) also where a whole client is signed out (suspension), plus (a); (c) inside the general session sign-out routine. **Picked: (b)** — (a) alone misses a closed tab, which never makes a request; (c) reaches every sign-out in the product for a case that only suspension produces.

**Item 5, where the visit's language lives.** (a) on the visit row; (b) in the operator's browser only; (c) always the client's default, switch lasts until reload. **Picked: (a) (owner)** — every visit opens in the client's default language, so the operator sees what the client sees; a switch lasts until the visit ends; nothing passes to the next operator. (b) needs no database change but can open a training visit in a language the client doesn't use; (c) undoes the switch on every reload.

## The design, item by item

### 1. Stale comments (comments only)

- `SupportVisits.VisitHeader` summary (`server/FourC.Cmms.Api/Features/Support/SupportVisits.cs` ~:25-29) and the comment in `Sessions.SupportAllowsAsync` (`server/FourC.Cmms.Api/Infrastructure/Sessions.cs` ~:177-178): say the response header names the visit for diagnosis and tests only; the web does not read it; an old tab is stopped by `SupportVisitGuard` (409 `visit-changed`) before anything runs. The header stays (server tests read it; it helps trace a visit).
- Also the `SupportVisits.Check` doc comment: say that a visit skips the client's own network rule entirely, including the "can't tell" case (Task 5 minor).

### 2. Old tabs, person by person

**Server.** `SupportVisitGuard` gains a second header, `X-Expected-User`: the id of the person the page loaded (from `/auth/me`). On a signed-in client request under `/api` (same exemptions as today: not `/api/operator`, not anonymous, no tenant claim → pass), when `X-Expected-User` is present and is not the cookie's person id (`ClaimTypes.NameIdentifier`), the request is answered exactly like today's mismatch: 409, code `visit-changed`, title "This tab belongs to another sign-in. It will reload." `X-Expected-Visit` is checked as today. Either header failing refuses; neither present passes. In a support visit the person id is the organization's support account, so the existing visit check still separates two visits to the same organization.

**Office web** (`web/src/support.ts`, `web/src/api/client.ts`, `web/src/auth/AuthContext.tsx`): when `/auth/me` answers, the page remembers the person id as well as the visit (today `setLoadedVisit`); every client API call then sends both headers (still nothing before `/auth/me` has answered, and nothing on `/operator` paths). The 409 handling is unchanged: reload to `/`. Signed out (`cmms:unauthorized`) forgets both.

**Technician view** (`web/src/tech/api.ts`): its calls send `X-Expected-User` with the person the phone holds (the stored `userId` that `confirmUser` keeps), except:
- `/auth/me` (`fetchMe`) sends none: it is how the phone learns who is signed in, and `confirmUser` already handles a different person (wipes the previous copy, keeps their queue).
- A queued change (`sendChange`) sends the change's own `userId`. A 409 `visit-changed` on a queued change is treated like today's 409 `otherUser`: the change stays, untouched, for its owner, and the loop stops.
- Any other tech call answered 409 `visit-changed` reloads the technician view from `/tech/`, where the identity check runs again.
- No stored person yet (first sign-in on the phone): no header.

**Phones are covered (designer's call).** The Android app runs this same technician view inside its WebView, so from the deploy every phone sends `X-Expected-User`. That is where queued changes and shared-phone person switches really happen, which is what this item protects. Leaving phones out would need a switch on the app's user agent (`4CCMMS-Android/`) for no gain. The order of calls makes a reload loop impossible: `confirmUser` (whose `/auth/me` sends no header) runs before anything is fetched or sent, at start-up and in `ensureUser`. A phone whose stored person and cookie differ gets one 409 → reload → `confirmUser` switches to the signed-in person (wiping the previous copy, keeping their queue), after which the headers match. A phone still running the precached 0.30.1 technician page sends no new header until its page updates: today's behaviour.

**Not covered, on purpose:** API keys and other callers that send no header are not checked (as in 0.30.1). A 0.30.1 page still open after the deploy sends only `X-Expected-Visit` and keeps exactly today's protection until it reloads. Log out from an old tab reloads onto whoever is signed in now instead of signing out (accepted in 0.30.1, ruling R26).

### 3. A failed Open client

`ConsoleClientEndpoints.OpenAsync` (~:579): once the visit and its log lines are saved, a failure in `SignInGate.StartSupportVisitAsync` (the session save or the cookie write), cancellation included, ends that visit through `SupportVisits.EndAsync` on a fresh platform context with no cancellation token, then the error is rethrown (the console shows its normal error). `EndAsync` writes the end lines in both logs and signs out the session if it was already saved. The end reason is a new value, `SupportVisitEnds.OpenFailed`; the console's Visits list shows it as "Open didn't finish". The client's activity log shows a started line and an ended line, like any other visit.

### 4. Dead visits end at once

- **Suspension** (`Subscriptions.ApplyAsync`, the nightly run and the console's manual suspend both go through it): after the transaction that signs the client's sessions out commits, the client's open visits end through `EndAsync` with `ClientUnavailable`. A failure there is logged and the state change stands; the hourly `CloseStaleAsync` closes what is left. (Deleting a client only happens from Suspended, so its visits are already ended.)
- **A signed-out support session** (`Sessions.ValidateAsync` ~:236): when a request arrives on a support session that is no longer active and its visit is still open, the visit ends with its `StaleEnd(now)` reason (normally `ClientUnavailable`) before the request is refused. When `StaleEnd` is null (not expected: a support session is only signed out by its visit's end or a whole-client sign-out), the request is refused as today and the hourly job decides.
- **The operator hooks** (`ConsoleOperatorEndpoints` deactivate ~:406 and reset ~:478) and the new suspension hook run after their commit; a failure in them is logged, not answered as a 500, because the change stands (Task 4 minor).

### 5. A visit's language

- Database: `SupportVisits.Language` (nullable, same length and rule as `AppUser.Language`), one EF migration. The same migration clears `Language` on every support account (`IsSupportAccount`), since 0.30.1 visits may have saved one there.
- `PUT /api/auth/me/language` on a support session writes the visit's `Language` (null goes back to the organization's default); anyone else's request writes their own account, as today.
- `GET /api/auth/me` on a support session reports `user.language = Languages.Effective(visit.Language, organization default)` and `user.languageChoice = visit.Language`. Everyone else is unchanged.
- No web change is needed: the language switch already saves through that endpoint and the app already applies `/auth/me`'s language.

### 6. The console is English, left to right

The console (`/operator`) is English only. At start-up on an `/operator` path the page uses English and left-to-right without reading or writing the browser's stored client language (`cmx.language`); the client sign-in's account language (`AuthContext`) is not applied on `/operator` paths; `OperatorApp` sets English and left-to-right on mount (for any in-app navigation into the console). The stored client language is left untouched, so the client app and its sign-in page keep using it.

### 7. No test e-mail in a visit

- Web: Settings › Notifications hides "Send me a test e-mail" when `me.support` is set.
- Server: `POST /api/email/test` on a support session answers 400 "CWorks support has no e-mail address to send a test to. Ask one of the organization's administrators to send it." (with its Arabic entry), and queues nothing.

### 8. The settings line leaves system e-mails

`EmailTemplates.Layout` already drops the "Change your e-mail settings in CMX." line for platform e-mails (`platform: true`). Every template sent as a client system e-mail (queued with `system: true`, which ignores the organization's switches and the person's opt-outs) gets the same footer without that line: sign-up confirmation, invitation, password reset, two-step change notice, sign-in alert, access review due, monthly copy ready, subscription reminder and the CWorks support visit e-mail. The footer keeps the organization's name. E-mails people can turn off (work orders, requests, the test e-mail, import finished…) keep the line. The tests that assert the line on the reminder and the invitation (`SubscriptionReminderTests` ~:72, ~:117) change to assert it is gone, and one test checks an ordinary notification still has it.

### 9. Review minors (triage)

**Taken into 0.30.2**

| From | Minor | What 0.30.2 does |
|---|---|---|
| Task 4 | A stale cached "last used" can end a live visit near the 30-minute mark (the client session's state is cached 60 s; the console's own use updates the database but not that cache) | Before ending a visit because its console session looks unusable, read the visit's check again from the database (cache bypassed) and end it only if it is still unusable. Test: console used after the cache was filled, client request at 30 min + a few seconds → visit goes on. |
| Task 4 | Operator deactivate/reset hooks failing after commit answer 500 although the change stands | Logged, answered OK (item 4). |
| Task 4 | Test gap: the `ClientUnavailable` path through a request | Covered by item 4's tests. |
| Task 2 | The devices sign-out test uses a random device id, so it proves nothing | Use the real support session's id. |
| Task 5 | Import statuses Starting and Stopping untested for the support block | Add both cases to the existing test. |
| Task 5 | `Check`'s doc comment doesn't mention "can't tell" is skipped in a visit | Item 1. |
| Task 6 | No negative test for who gets the support e-mail | Add: the support account, service accounts, inactive and anonymised people get none. |
| Task 6 | `timeZone` optional on `SupportVisitStarted` | Required (the template is touched for item 8). |
| Task 6 | The Arabic paragraph of the support e-mail is translated twice | Translated once (each line), not again by `Layout`. |
| Task 6 | The operator-inactive case is missing from the "only live visits are named" test | Add it. |
| Task 8 | No tests for the strip's Leave, or for the strip replacing the client banner | Add web tests. |
| Task 9 | Docs: the refusal text for an unconfirmed sign-up isn't quoted; a long bullet in `SECURITY_AND_ACTIVITY.md` ~:316-318 | Fixed in the docs pass. |

**Checked, no change needed**

- Task 5: `ImportRunningAsync` uncached per support write: the filtered unique index on `LegacyImportJobs.TenantId` (statuses Queued…Stopping) serves that query.
- Task 9: `CLIENT_CONSOLE.md` "imports waiting to start do not count": already reworded in the 0.30.1 fix wave (~:160).
- Task 8: Latin names inside Arabic sentences: the 0.30.1 Arabic screenshot of the strip reads correctly; looked at again in the visual check.
- Task 3: console responses carry `X-Support-Visit`: harmless now that the web doesn't read it (item 1).

**Left as they are** (cosmetic, theoretical, or ruled in 0.30.1)

- Task 2: `PasskeyEndpoints` filter placed after the routes; the guard allow-list keyed by line (pre-existing); a test session row left in the per-class database; a long comment in `AdminEndpoints.cs` ~:49.
- Task 3: `Infrastructure` → `Features.Support` layering and a long line in `Infrastructure.cs` ~:36; an earlier client session not revoked (ruling R8); `SavedAsync` leaving ChangeId/Source unset on hand-written entries (pre-existing, its own review); read-back queries not in a transaction (theoretical); Log out from a browser holding both cookies ends the visit (intended).
- Task 4: the touch update lacks a RevokedAt guard and repeats the console's own touch (the checks run first, so it can't revive anything); other test gaps (negative scoping, set-up-again branch, weak console GET assertion).
- Task 5: `using` order in two files; the import refusal sends no `X-Subscription` header (the web shows the server's message, which is right).
- Task 6: notice failure only logged; same-operator overlapping visits share change counts (needs two browsers at once); a visit started before the review period isn't repeated in the next review (it is in the previous one); a `LocalWhen` helper (tidy); a pre-0.30.1 signed review shows `[]` not null; a queued-then-failed e-mail still counts for the day (at worst one missed e-mail); `/me`'s extra query.
- Task 7: all (date sort, React keys, tests tied to rendering, the hidden button when the operator isn't loaded, owner derivation tests, substring assertions, its own modal).
- Task 8: `?userId=` read at mount only; the strip unreachable in the technician view (by design); `ClientNetworksTick` prop naming, a dead `title={undefined}`, the tick's error clearing.

## Docs and release

- `CHANGELOG.md` 0.30.2 section; `docs/CLIENT_CONSOLE.md` "Opening a client" (language per visit, no test e-mail in a visit, a failed open ends its visit, suspension ends visits at once, "Open didn't finish"); `docs/SECURITY_AND_ACTIVITY.md` (old tabs now checked person by person, office web and technician view); `docs/TECHNICIAN_APP.md` (a tab or phone whose sign-in changed reloads onto the person signed in now; a queued change is only ever sent as the person who made it, now checked before the server reads it); the release notes say phones get this with the deploy. (No doc describes the e-mail footer today.)
- `VERSION` 0.30.2 through `scripts/release.sh 0.30.2` only after the owner's word.

## Testing

- Server (xUnit, existing support test classes): the guard with `X-Expected-User` (match, mismatch, absent, console path, anonymous, together with `X-Expected-Visit`); failed open (forced failure in the session start → visit ended `OpenFailed`, both log lines, no open visit left); suspension ends visits; a request on a signed-out support session ends its visit; the 30-minute cache case; visit language (set in a visit → visit row, not the account; `/me` reports it; a new visit starts at the default; ordinary people unchanged; the migration clears support accounts' language); test e-mail refused in a visit; footers (system e-mails without the line, an ordinary one with it); the minors' tests above.
- Web (vitest): both headers sent after `/auth/me`, none before, none on `/operator`; the technician view's header rules (none on `fetchMe`, the change's own user on a queued change, 409 `visit-changed` → `otherUser` for a change and a reload for other calls); the console start-up ignores `cmx.language`; the test button hidden in a visit; strip Leave and strip-replaces-banner.
- Gate before release: CI's exact Release build, full server suite in halves, web build and tests, the usual config and shell checks.
- Visual check on the local stack: a visit in Arabic then English across a reload, then a second operator's visit opens in the default; the console after an Arabic visit is English and left to right; Settings › Notifications in a visit; the support e-mail in Mailpit (no settings line); two tabs, then an ordinary sign-in as another person in one → the other reloads on its next action; the technician view at `/tech/` in desktop Chrome (the same page the phone runs): a change queued offline as person A, then signed in as B in another tab → A's change stays queued, the view reloads onto B.
- Phone check (the owner's, after release, as for earlier technician-view changes; there is no Android emulator on the Mac): a change made offline goes out when signal returns; signing out and in as another person on the same phone keeps the first person's queued change for them and shows the second person's jobs.

## Designer's calls (for the owner to check)

1. Phones get item 2 with the deploy (they run the same technician view); the owner's phone check follows the release.
2. A failed Open client ends its visit with a new reason, shown in the console as "Open didn't finish".
3. Suspension ends the client's visits at once; deletion needs no hook (it only happens from Suspended).
4. The `X-Support-Visit` response header stays (tests and tracing), only its comments change.
5. The test e-mail button is hidden in a visit and the server refuses it there, instead of sending to the operator's own address (that address would show in the client's e-mail log).
6. All nine system e-mails lose the settings line, not only the support one; the footer keeps the organization's name.
7. The migration also clears any language 0.30.1 visits saved on the support accounts.
8. The minors triage above: twelve taken, four closed with no change, the rest left.

## Left to the builder

- Exact names: the web helper that holds the loaded person (e.g. extend `setLoadedVisit` to a small `setLoaded({ userId, visitId })`), the server constant for `X-Expected-User`, the migration's name, the console label key for `OpenFailed`.
- The Layout parameter's name for "no settings line" (reuse `platform`, or a clearer `system`), as long as platform e-mails keep their behaviour.
- Where the start-up language rule for `/operator` lives (`main.tsx` or `language.ts`), and how `OperatorApp` sets Mantine's direction.
- Task order and how to split the work into reviewed tasks.
