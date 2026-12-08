# Task 10 report: Shadow mode (start, sync now, nightly, stop, Go live)

Commit: 3264918f feat(shadow): start, sync now, nightly syncs, stop and Go live (0.45.0)

## Implemented
- `ShadowEndpoints.cs` (new, mapped on the data-import group from `MapLegacyImportEndpoints`), all `OwnerPolicy` (Support gets 403):
  - `POST /shadow/start`: 404 / practice -> `PracticeNoShadow` / already on -> `ShadowAlready` (new text) / open job -> 409 / then `ImportFromLinkAsync(startShadow: true)`, i.e. Task 9's D5 check, `CanImport`, `NextStart` and `NoLink`/`LinkNotChecked` unchanged. The same save sets `ShadowSince`, `ShadowStartedById/Name`; operator log `ShadowSyncStarted` (in place of `LegacyImportQueued`); gate cache invalidated. Answers 200 (R25).
  - `POST /shadow/sync {applyRemovals, final}`: open job 409, `CanSync(SyncFactsAsync)`, `NotBefore` = `NextStart(now, LastCheckMb)` unless final (null when it can start now, status Waiting otherwise), logs `SyncNow` or `FinalSync` plus `RemovalsLetThrough`, then `QueueAsync` wakes the scheduler.
  - `POST /shadow/stop`: `ShadowSince = null`, `NotShadow` refusal when off, Queued/Waiting `Sync` -> Stopped, running one goes on, `SetupSince`, link and data untouched, log `ShadowSyncStopped`.
- `LegacyImportEndpoints.cs`: `Open`, `QueueAsync`, `ImportFromLinkAsync` made internal (start flag added). Go live now also: `ShadowSince = null`, stops a queued/waiting sync, and `EndLinkAsync` uses `LegacyLinkRemoval.RemoveOwnedAsync` (owner: secret + sharers; sharing row: row only, secret kept), logs `LegacyLinkRemoved` with reason "Go live" (and one line per sharer). No second removal written.
- `LegacyImportScheduler.cs`: `QueueNightlySyncsAsync` (before `StartNextAsync`; D16 via `ShadowRules.NightlyDue`; tenants with ShadowSince, active, not live, with a link, no open job; `StartedBy "Nightly sync"`, no operator; unique-index race skipped to the next pass), `PruneSyncsAsync` (after Announce; D18; only announced ended syncs, only Kind Sync), `AnnounceEndedAsync`: Sync and TestLink send no per-job e-mail (NotifiedAt and the `LegacyJobEnded` operator-log line still happen); a failed sync mails `ShadowStartedById` through `ShadowSyncFailing` when `ShouldMailFailure` holds for the three ended syncs as of that job (so a batch mails once, not per job).
- `EmailTemplates.ShadowSyncFailing(client, error, consoleUrl)`; `LegacyImportTexts.PracticeNoShadow`, `ShadowAlready`.
- Console texts are English only, so no ar/en keys.

## Tests (`ShadowSyncTests`, 12; fixture `ShadowSyncFixture` = fake machine + UTC night window opening 3 h after the class starts, so requests are always outside it; nightly passes use `Open + n minutes` instead of 22:10 Cairo, since the real-time endpoints need a deterministic window)
Start_needs_a_checked_link, Start_refuses_a_practice_copy_and_a_support_operator, Sync_now_waits_for_the_night_when_large_unless_final, Sync_now_is_refused_when_shadow_is_off_or_there_is_no_link, Nightly_queues_one_sync_per_client_per_night, Nightly_skips_clients_that_are_live_inactive_or_without_a_link, Two_failed_nights_mail_once (also a new streak after a Done night), A_test_of_the_link_mails_nobody (D17 TestLink), Thirty_syncs_are_kept, Stop_keeps_the_data_and_setup, Go_live_removes_the_link (secret gone, WentLiveAt, PM `NextDueDate == Today-6`), Go_live_of_a_practice_copy_keeps_the_shared_secret.

## TDD evidence
RED (`PracticeNoShadow` text added first so it compiled; routes absent):
`WT=... cmx-test "FullyQualifiedName~ShadowSyncTests" -- xUnit.MaxParallelThreads=2`
`Failed!  - Failed:    12, Passed:     0, Skipped:     0, Total:    12` (405 for the routes, no nightly sync queued, `A_test_of_the_link_mails_nobody` failed on the generic e-mail, Go live left the link: `Assert.Null() Failure ... LegacyLink {...}`).
GREEN: same command: `Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12`.
Step 4 plus the touched classes: `ShadowSyncTests|LegacyImportQueueTests|SetupStageTests|ShadowRulesTests|LegacyLinkTests|ArabicCoverageTests|LocalizationFileTests`:
`Passed!  - Failed:     0, Passed:    72, Skipped:     0, Total:    72`.
(No `LegacyImportSchedulerTests` class exists; `LegacyImportQueueTests` is the scheduler's.) No `Synthetic4Csql%` databases or `cmx_ro_%` logins left.

## Files
server/FourC.Cmms.Api/Features/Migration/{ShadowEndpoints.cs (new), LegacyImportEndpoints.cs, LegacyImportScheduler.cs, LegacyImportTexts.cs}; server/FourC.Cmms.Api/Features/EmailTemplates.cs; server/FourC.Cmms.Tests/ShadowSyncTests.cs (new).

## Self-review
- D16 one sync per night, busy retried at later pass: tested. D15: tested (250 MB waits to `Open`, final null). D17: one mail per streak, none for Sync/TestLink, no secret in mail (tested for server/login/password). D18: 30 newest kept, Import/Check never pruned (tested). Stop and Go live: tested. Every shadow route has OwnerPolicy; Support 403 tested.
- Go live still requires `SetupSince` (existing `NotInSetup`) and no open job (so the "queued sync becomes Stopped" in Go live is only a race guard).

## Concerns
- Nightly does not pre-check `CanSync` (room, suspended): per the brief only active/not-live; the machine re-checks and a refused sync fails, so a suspended or full client mails after two nights.
- `ClientDeletionTests` not run (it calls `AnnounceEndedAsync`, whose signature is unchanged).
- A shadow client that never completed its first import (no `SetupSince`) cannot Go live; Stop is the way out.

## Fix round 1/5 (I10-1, S10-1)

### I10-1: Go live deleted the secret before it was saved
- `LegacyLinkRemoval` (LegacyLinkSecrets.cs) is split into `SharersOfAsync` (read only), `DeleteSecretAndSharersAsync` (the irreversible half) and `RemoveOwnedAsync`, which composes the two. `DELETE /link` and client deletion still call `RemoveOwnedAsync`/`OfDeletedClientAsync`, unchanged in behaviour.
- `GoLiveAsync` (LegacyImportEndpoints.cs): `EndLinkAsync` is replaced by two halves. `StageLinkEnd` runs before the save: it reads the sharers, removes the link row and adds the operator-log lines. `FinishLinkEndAsync` runs only after `SavedAsync` succeeds: it stops queued/waiting syncs (the immediate `ExecuteUpdate` moved here) and then deletes the secret and the sharers' rows. If that last step throws, it is logged (no secret in the line) and Go live still answers OK: the client is live, and nothing points at the secret any more.
- Test `Go_live_deletes_the_secret_only_after_it_is_saved`: `ShadowSyncFixture` now wraps `ILegacyLinkSecrets` in `SpySecrets`, whose `OnDelete` hook reads the tenant and the owner's link row at the moment of the delete. It asserts `(WentLiveAt set, owner row gone)` at that moment, then that the sharer's row and the secret are gone afterwards.

### S10-1: `/shadow/start` order
- `StartAsync` now asks: no owned link -> `NoLink`; practice -> `PracticeNoShadow`; `ShadowAlready` (my extra check, kept here, third, after practice); then `ImportFromLinkAsync` asks D5 (`LinkNotChecked`), `CanImport`, and last the open job -> 409 (new check in `ImportFromLinkAsync`, only when `startShadow`; the other callers still ask it first in `ImportAsync`).
- `Start_needs_a_checked_link` first seeds a Waiting job with no link and asserts 400 `NoLink`, then removes that job so the rest of the test is as before.

### RED (before the fix; new tests added, code unchanged)
`WT=... cmx-test "FullyQualifiedName~ShadowSyncTests" -- xUnit.MaxParallelThreads=2`
```
Failed Start_needs_a_checked_link: expected 400, got 409: "A check or import is already waiting or running for this client."
Failed Go_live_deletes_the_secret_only_after_it_is_saved: Expected: Tuple (True, False)  Actual: Tuple (False, True)
Failed!  - Failed: 2, Passed: 11, Skipped: 0, Total: 13
```

### GREEN
`WT=... cmx-test "FullyQualifiedName~ShadowSyncTests|FullyQualifiedName~LegacyLinkTests|FullyQualifiedName~SetupStageTests" -- xUnit.MaxParallelThreads=2`
```
Passed!  - Failed: 0, Passed: 34, Skipped: 0, Total: 34
```
`... "FullyQualifiedName~ClientDeletionTests"`
```
Passed!  - Failed: 0, Passed: 20, Skipped: 0, Total: 20
```
No `Synthetic4Csql` databases and no `cmx_ro_%` logins left.
