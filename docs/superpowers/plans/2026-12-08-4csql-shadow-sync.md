# CMX 4CSQL Shadow Sync (first client OFOQ Midar) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A client's CMX organization follows its live 4CSQL database through a read-only link: a normal first import, then a sync every night and on demand that mirrors 4CSQL, deletions included, behind a removal guard. The organization stays look-only (setup stage) with a few shadow rules, each sync shows a comparison with 4CSQL, a practice copy sends nothing, and on switch day Go live removes the link.

**Architecture:**
- **Data:** new entity `LegacyLink` (one per client; the connection details live only in AWS Secrets Manager); `Tenant.ShadowSince` and `Tenant.Practice`; `LegacyImportJob` gets `LinkId`, `ApplyRemovals`, `Final`, a nullable `BackupId` and two new kinds, `TestLink` and `Sync`.
- **Importer** (`server/FourC.Cmms.Migration`): skipped-table tracking in `Legacy`, an optional snapshot read, and **mirror mode** (`LegacyImportOptions.Mirror`): details and child sets are brought into line during the passes, every 4CSQL key read is recorded in a `MirrorBook`, and a final **Remove** stage removes what 4CSQL no longer has, kind by kind, through the pure `MirrorGuard`. It also builds the comparison.
- **Server** (`server/FourC.Cmms.Api/Features/Migration/`): `LegacyLinkSecrets` (AWS or a local folder), `LinkConnection` (the connection string and the read-only probe), link and shadow endpoints on the console's data-import group, the machine connecting to the link instead of restoring a backup, nightly syncs in `LegacyImportScheduler`, and the pure `ShadowRules`. Shadow rules in `SubscriptionGate`; practice rules in `EmailOutbox`, `EmailSenderService` and `PushOutbox`.
- **Web:** the shadow and practice banners, the phone refusing changes at once, the Login field on the People form in shadow, the sync list in Settings › Import, and the console's Live link and Shadow sync parts.
- **Infrastructure:** optional `cmms.yml` parameters for VPC peering to the 4CSQL VPC, the route both ways and port 1433 from the import machine only; Secrets Manager permissions for the app and the machine.

**Tech Stack:**
- ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, Microsoft.Data.SqlClient; the new package `AWSSDK.SecretsManager` (Task 8).
- xUnit + `SkippableFact` + `ApiFixture`; the synthetic 4CSQL database (`Tests/Legacy/Synthetic4Csql.cs`) changed between syncs.
- React 19 + Mantine 8 + react-query + Vitest (no DOM: `renderHtml`).
- CloudFormation (`infra/aws/cmms.yml`), GitHub Actions (`.github/workflows/deploy-aws.yml`).

**Spec:** `docs/superpowers/specs/2026-12-08-4csql-shadow-sync-design.md`, approved by the owner on 8 Dec 2026.
- "§N" means the spec's section "The design" §N. Its calls 1–11 are decided; do not reopen them. The decisions in this plan's Global Constraints (D1–D20) settle what the spec left to the builder.
- Planned against `feature/shadow-sync` at main 8a1b47f4 (v0.43.0). Line numbers are 8a1b47f4's: find code by the name quoted. Before the release the controller merges main (0.44.0, 0.44.1) into this branch.
- **Release number:** proposed **0.45.0** (RFQs and later releases move up one); the owner confirms it before Task 1. The plan writes it `0.45.0` / `0450`; change both together if the owner picks another.
- The real-data check at the end is the controller's release gate, not a task. The owner's rollout steps (network approval, the read-only login, OFOQ Midar's link) follow the spec's *Rollout*, after the release.

## Global Constraints

- **Never write to a 4CSQL database.** The link's login must only read. Everything this plan reads from 4CSQL is `SELECT`. CMX never changes the 4CSQL database's settings (no `ALTER DATABASE`, no snapshot switch).
- **A glitch never removes data.**
  - Removals happen only in the final Remove stage, after every read pass of the run finished.
  - A kind whose 4CSQL table was skipped is never removed, not even with "apply removals".
  - A ref counts as **seen** as soon as its 4CSQL row is read, before any rule that might skip the row.
  - A SQL error that leaves the 4CSQL connection not `Open` is a lost link, not a skipped table: `Legacy.Try` rethrows it, so the run fails before the Remove stage.
- **Per-record cost (0.40.0 lesson).** Mirror code that runs for every work order loads each detail kind once (or a page of `BatchSize`) into dictionaries keyed by work order. It never calls `ChangeTracker.Entries<T>()`, `DbSet.Local` or `DetectChanges` per work order. Task 5 counts `ChangeTracker.DetectingAllChanges` around one sync and asserts it is at most the number of batch saves.
- **Secrets:**
  - The password and the other link details exist only in the secret `cmms/legacy-link/<organization id>` (or the local folder store).
  - No log line, job error, operator-log entry, e-mail or API answer carries the server address, login or password. The fixed texts of D12 replace every SQL error.
  - Never print secrets in a terminal either.
- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/shadow-sync`, branch `feature/shadow-sync`.
  - Helpers `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`.
- **Commands:**
  - Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>" -- xUnit.MaxParallelThreads=2` (several classes: `FullyQualifiedName~A|FullyQualifiedName~B`).
  - Tests of classes on `ImportMachineFixture` (the machine run in-process): `WT=$WT $H/cmx-test-import "FullyQualifiedName~<Class>"`.
  - Migration: `WT=$WT $H/cmx-ef ShadowSync0450`.
  - Web tests: `WT=$WT $H/cmx-web <filter>`.
  - Production web build of the committed head: `BRANCH=feature/shadow-sync $H/cmx-web-build` (commit first).
  - CloudFormation lint: `WT=$WT $H/cmx-lint`.
  - Exit code 235 means the SQL container ran out of memory: `docker start cmmsx-sql-1`, then re-run.
- **How tests run:**
  - Never run `npm` or `dotnet` on the Mac.
  - Run one SQL-backed command at a time. Implementers run only filtered tests; the full gate is the controller's.
  - Run `ClientDeletionTests` on its own.
- **Commits:**
  - Every commit ends with a blank line and `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - Commit only your own files. Never stash, reset or switch branches. No push.
  - Keep the owner's e-mail out of code and docs.
  - Do not dispatch subagents.
  - Task 1's first commit also adds the spec and this plan.
- **Words:**
  - Every user-visible text has Arabic, in server `server/FourC.Cmms.Api/Localization/ar.json` and web `web/src/locales/ar.json` (with `en.json`). Check that a key does not exist before adding it. `LocalizationFileTests`, `ArabicCoverageTests` and the web locale tests catch repeats and gaps.
  - The console is English only (no Arabic keys for console texts).
  - Server texts are English constants, translated at the edge (`Translator.T`, problem titles).
  - The owner checks the Arabic before the release. Fixed texts (S = server, W = web):

    | | English | Arabic |
    |---|---|---|
    | S | Changes open in CMX on switch day. Keep working in 4CSQL for now. | ستُتاح التعديلات في CMX يوم الانتقال. واصل العمل في 4CSQL حالياً. |
    | S | This client's data comes from 4CSQL until switch day, so work data can't be changed here. Add it in 4CSQL. | تأتي بيانات هذا العميل من 4CSQL حتى يوم الانتقال، لذا لا يمكن تعديل بيانات العمل هنا. أضفها في 4CSQL. |
    | S | This is a practice copy: nothing is sent to anyone. | هذه نسخة تدريب: لا يُرسل أي شيء إلى أي أحد. |
    | W | Your data is copied from 4CSQL every night (last copy: {{when}}). Keep working in 4CSQL; changes open in CMX on switch day. | تُنسخ بياناتك من 4CSQL كل ليلة (آخر نسخة: {{when}}). واصل العمل في 4CSQL؛ ستُتاح التعديلات في CMX يوم الانتقال. |
    | W | Your data is copied from 4CSQL every night. Keep working in 4CSQL; changes open in CMX on switch day. | تُنسخ بياناتك من 4CSQL كل ليلة. واصل العمل في 4CSQL؛ ستُتاح التعديلات في CMX يوم الانتقال. |
    | W | Practice copy: nothing here is real, and nothing is sent to anyone. | نسخة تدريب: لا شيء هنا حقيقي، ولا يُرسل أي شيء إلى أي أحد. |
    | W | 4CSQL sync | المزامنة مع 4CSQL |
    | W | Last copy | آخر نسخة |
    | W | In 4CSQL / In CMX | في 4CSQL / في CMX |
    | W | Matches / Differs | متطابق / مختلف |
    | W | Stock differs on {{count}} parts (warning only). | يختلف المخزون في {{count}} صنف (تنبيه فقط). |

    The phone's refusal (W key `subscription.shadowPhone`) uses the first S text and its Arabic.

- **Decisions (D1–D20):**
  - **D1 Link storage.**
    - `LegacyLink : Entity, ITenantOwned`: `TenantId`; `SecretName` (200); `Guid? SharedFromTenantId`; `SavedAt`; `SavedBy` (200); `Guid? SavedById`; `Guid? ShadowStartedById`; `string? ShadowStartedByName` (200).
    - Unique index on `TenantId`.
    - No details are kept in the row. "Last tested" and "last used" are read from the client's jobs that carry `LinkId`.
    - Treat `LegacyLink` everywhere exactly as `LegacyBackup` is treated: grep `LegacyBackups` in `OrganizationEraser`, `ClientDeletionWorker`, the organization export, guard lists and the deletion and export tests.
  - **D2 Shadow and practice fields.** `Tenant.ShadowSince` (`DateTimeOffset?`) and `Tenant.Practice` (`bool`, default false). Shadow mode is `ShadowSince != null`; the gate treats a shadow organization as look-only even before its first import has set `SetupSince`.
  - **D3 Jobs.**
    - `LegacyJobKind { Check, Import, TestLink, Sync }`. `LegacyImportJob.BackupId` becomes `Guid?`, plus `Guid? LinkId`, `bool ApplyRemovals`, `bool Final`.
    - Check constraint `CK_LegacyImportJobs_Source`: `([BackupId] IS NULL AND [LinkId] IS NOT NULL) OR ([BackupId] IS NOT NULL AND [LinkId] IS NULL)`.
    - `LinkId` has no foreign key: jobs stay as history after a link is removed.
    - A nightly sync has `StartedBy = "Nightly sync"` and `OperatorId = null`.
  - **D4 Shared secrets.**
    - "Use the link of" is allowed only when the target client has `Practice` and the source client has a link of its own (`SharedFromTenantId == null`). The practice row copies `SecretName` and sets `SharedFromTenantId`.
    - Removing a link that owns its secret deletes the secret **and every row that shares it**. Removing a sharing row never deletes the secret.
  - **D5 Which check counts.** An import or the start of shadow sync from the link needs a `Done` check with this `LinkId` created at or after the link's `SavedAt`. Changing the link asks for a new check.
  - **D6 Mixed sources.** While `ShadowSince != null`:
    - a check or import from a backup is refused ("Stop shadow sync first.");
    - an import from the link is refused ("Use Sync now.");
    - a check from the link is allowed, because it does not touch the organization.
    - D6 is a rule of the `POST /check` and `POST /import` endpoints only. The import that Start shadow sync queues is not subject to it.
  - **D7 Apply removals.** It lets through the "4CSQL returned none" and "more than 10 %" holds, once, for that sync only. It never lets through a skipped table.
  - **D8 Synthetic refs** that no 4CSQL row produces are never removed: `site:LEGACY` and every `nameplate:*` field definition. The implementer of Task 4 lists any other synthetic ref found in the importer in `MirrorKinds.Never`.
  - **D9 Removal order.** The Remove stage removes children before parents, in the order of `MirrorKinds.All`. Removal is `db.Remove` through the batcher: soft for `ISoftDeletable`, hard for plain rows. A hard delete refused by a foreign key is a bug to fix in the task that meets it, by removing the dependent 4CSQL-made row first. It is never caught and skipped.
  - **D10 Balances.** After the Remove stage removed any stock transaction, balances are worked out again with the same code as the materials pass. Task 6 extracts it as `InventoryImport.RecomputeBalancesAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)`.
  - **D11 Snapshot.**
    - The importer runs `LegacySnapshot.BeginAsync` before the first read. It sends one batch that starts a snapshot transaction (`SET TRANSACTION ISOLATION LEVEL SNAPSHOT; BEGIN TRAN`) only when `sys.databases.snapshot_isolation_state = 1` for `DB_ID()`, and returns whether it did.
    - After the last read it sends `IF @@TRANCOUNT > 0 ROLLBACK`.
    - The report's `Snapshot` flag records whether a snapshot was used. Nothing on the 4CSQL side changes.
  - **D12 Link errors.** The machine maps every failure to open or probe the link to a fixed `LegacyImportTexts` constant and never to `ex.Message`:
    - `LinkUnreachable`: "The 4CSQL server didn't answer. Check the network path and that SQL Server is running."
    - `LinkLoginFailed` (SQL error 18456): "4CSQL refused the login. Check the login and password saved in the link."
    - `LinkTls` (an `AuthenticationException` inside, or "SSL Provider" or "TLS" in the message): "The 4CSQL server's SQL Server can't make an encrypted connection with TLS 1.2. Update SQL Server on that server first."
    - `LinkCanWrite`: "This login can change the 4CSQL database. Use a login that can only read (db_datareader)."
    - `LinkGone`: "The live link was removed."
    - `LinkNot4Csql` reuses `Not4Csql`.
    - A `SqlException` from the 4CSQL connection later in the run (the link lost mid-sync) also ends the job with `LinkUnreachable`.
    - The machine's log line is `link failed: {code} (SQL error {Number})`.
  - **D13 Read-only probe.** Before reading, `LinkConnection.ProbeAsync` runs `SELECT IS_SRVROLEMEMBER('sysadmin'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE')`. Any 1 means `LinkCanWrite`. Test link, check, import and sync all run the probe.
  - **D14 Connection string.** `LinkConnection.Build` uses `SqlConnectionStringBuilder` with:
    - `DataSource = "{Server},{Port}"`, `InitialCatalog`, `UserID`, `Password`;
    - `Encrypt = SqlConnectionEncryptOption.Mandatory`, `TrustServerCertificate = true` (the server's own certificate, over the private network);
    - `ApplicationIntent = ReadOnly`, `ApplicationName = "CMX shadow sync"`, `ConnectTimeout = 15`, `Pooling = false`.
  - **D15 Night and size.**
    - A sync whose link's last passed check measured more than 200 MB gets `NotBefore` = the next night window start, unless it is `Final`.
    - The room rule for a sync is `ShadowRules.SyncRoomOk(usedMb, limitMb, lastCheckMb) => usedMb + Math.Max(50, lastCheckMb / 10) <= limitMb`.
  - **D16 Nightly.**
    - `ShadowRules.NightlyDue(now, lastSyncCreatedAt, zone)` is true when `now` is inside the window (`ImportWindow`, 22:00–06:00 Cairo) and no sync of the client was created since the current window opened.
    - A client with an open job is skipped and tried again at the next scheduler pass in the window.
  - **D17 Failure e-mail.**
    - Sync and TestLink jobs send no per-job e-mail: `NotifiedAt` is set without queueing.
    - When a sync ends `Failed`, `ShadowRules.ShouldMailFailure(lastThreeEndedSyncStatusesNewestFirst)` is `s[0] == Failed && s[1] == Failed && (s.Count < 3 || s[2] != Failed)`.
    - It then e-mails the operator `ShadowStartedById` once per streak: new template `EmailTemplates.ShadowSyncFailing(clientName, error, consoleUrl)`, sent the way `AnnounceEndedAsync` sends `LegacyJobEnded`.
  - **D18 Kept syncs.** After announcing, the scheduler hard-deletes ended `Sync` jobs of a client beyond its newest 30.
  - **D19 Shadow gate.**
    - `ShadowAllowed(path)` is true for `/api/users` and `/api/users/…`, `/api/roles` and `/api/roles/…`, and `^/api/employees/[^/]+/login$`.
    - The shadow refusal is 423 with header `X-Subscription: shadow` and code `organization-shadow`.
    - For a support visit the title is the second S text. For everyone else it is the first S text.
    - Read-only and ended keep their place before it. The shadow branch comes before the setup branch, so a shadow organization never answers `X-Subscription: setup`. Older phones pause and later replay a change only for `setup`.
  - **D20 Practice.**
    - A practice organization sends no e-mail at all, account e-mails included. Its people are created with a password on the user form, not invited. Separate e-mails are needed anyway, because one e-mail belongs to one organization (`RequireUniqueEmail`, unique `UserName`).
    - E-mail is refused when queued (`EmailOutbox.GateAsync`, before the `system` clause) and when sent (`EmailSenderService` marks a practice organization's pending rows `Failed` with "Practice copy: not sent.").
    - Push is refused when queued (`PushOutbox.QueueAsync`).
    - "Send to supplier" and "Send test e-mail" answer the third S text.

## Review Focus

1. **The connection drops in the middle of a sync** (4CSQL server restarted, network blip during the work pass). The job fails with `LinkUnreachable`; the Remove stage never runs, so nothing of any kind is removed; the next sync completes normally. *(Task 9, test `A_sync_that_loses_the_link_removes_nothing`.)*
2. **Records that did not come from 4CSQL survive every sync.** A person, their roles and site access, an invitation, and the login linked to a 4CSQL employee whose name changed in 4CSQL. After a sync the user is unchanged and the employee keeps `UserId`. *(Task 4, test `What_did_not_come_from_4CSQL_is_never_touched`.)*
3. **An older phone app in a shadow organization.** It gets 423 with `X-Subscription: shadow` and must show the change as failed with the server's text, never pause it and replay it after Go live. *(Task 13, `api.test.ts`: a 423 `shadow` answer is `rejected`, not `paused`; Task 11 pins that the server never answers `setup` for a shadow organization.)*
4. **A 4CSQL code deleted and created again.** An asset deleted in 4CSQL (removed by a sync) and later created again with the same number appears again in CMX, as a new record, and the comparison matches. The soft-deleted copy blocks nothing. *(Task 4, test `A_code_deleted_and_created_again_comes_back`.)*
5. **A password with `;`, `=`, `'` or `"` in it, or a wrong one.** Save, test, check and sync connect with the exact password. A wrong password fails with `LinkLoginFailed`, and the job error, the machine log and the console view never contain the server, login or password. *(Task 8, `LinkConnectionTests`; Task 9, `A_wrong_password_fails_cleanly_and_says_nothing_secret`.)*

---

### Task 1: Model and migration

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Core/Imports/LegacyLink.cs`.
- Modify:
  - `Core/Imports/LegacyImportJob.cs` (D3).
  - `Core/Tenancy/Tenant.cs` (D2, beside `SetupSince` :40).
  - `Core/Data/CmmsDbContext.cs`: the set `LegacyLinks`, its configuration and filter like `LegacyBackups`, the job's constraint.
  - Every place that reads `job.BackupId` as a `Guid` (compile errors guide you): `ImportMachineWork.WorkAsync`, `LegacyImportRules.LastCheckAsync`, `LegacyImportEndpoints.JobView`/`ViewAsync`.
  - The deletion, export and guard lists that name `LegacyBackups` (D1); the seeds in `OrganizationExportTests` and `ClientDeletionTests`.
- Migration: `WT=$WT $H/cmx-ef ShadowSync0450`. No data change.
- Test: `server/FourC.Cmms.Tests/ShadowModelTests.cs`.

**Interfaces (produces):** `LegacyLink` (D1); `Tenant.ShadowSince`, `Tenant.Practice`; `LegacyJobKind.TestLink`, `LegacyJobKind.Sync`; `LegacyImportJob.BackupId` as `Guid?`, plus `LinkId`, `ApplyRemovals`, `Final`.

- [ ] **Step 1: Write the failing tests** in `ShadowModelTests` (`ApiFixture`):
  - `A_job_has_one_source`: a job with both `BackupId` and `LinkId` throws `DbUpdateException`; one with neither throws; one with only `LinkId` and `Kind = Sync` saves and reads back `"Sync"` in the `Kind` column (raw SQL).
  - `One_link_per_client`: a second `LegacyLink` for the same tenant throws `DbUpdateException`.
  - `New_fields_start_empty`: a new organization reads `ShadowSince == null`, `Practice == false`.
  - `Deleting_a_client_deletes_its_link_row` (in `ClientDeletionTests`, with the other seeded tables).
- [ ] **Step 2:** Run `FullyQualifiedName~ShadowModelTests`. Expected: FAIL (does not compile).
- [ ] **Step 3:** Add the model; fix the `BackupId` readers (behaviour unchanged for backups); generate the migration. Check that it only adds columns, the table, the index and the constraint, and alters `BackupId` to nullable.
- [ ] **Step 4:** Run `FullyQualifiedName~ShadowModelTests|FullyQualifiedName~LegacyImportQueueTests|FullyQualifiedName~ClientDataImportModelTests|FullyQualifiedName~OrganizationExportTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~SiteFilterSqlTests|FullyQualifiedName~FilterLeakTests`, then `ClientDeletionTests` on its own. Expected: PASS.
- [ ] **Step 5:** Commit the spec, this plan and the task: `feat(shadow): live link, shadow and practice fields in the model (0.45.0)`.

### Task 2: Pure rules: the removal guard and shadow rules

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Migration/MirrorGuard.cs`; `server/FourC.Cmms.Api/Features/Migration/ShadowRules.cs`.
- Test: `server/FourC.Cmms.Tests/MirrorGuardTests.cs`, `server/FourC.Cmms.Tests/ShadowRulesTests.cs` (no database).

**Interfaces (produces):**
- `public enum MirrorHold { None, Skipped, Empty, TooMany }`.
- `public static class MirrorGuard { public static MirrorHold Decide(int cmxCount, int sourceCount, int removals, bool sourceSkipped, bool applyRemovals); }`
  - `removals == 0` → `None`;
  - else `sourceSkipped` → `Skipped`, whatever `applyRemovals` says;
  - else `applyRemovals` → `None`;
  - else `sourceCount == 0 && cmxCount > 0` → `Empty`;
  - else `removals > cmxCount * 0.10 && removals > 20` → `TooMany`;
  - else `None`.
- `public static class ShadowRules`:
  - `bool NightlyDue(DateTimeOffset now, DateTimeOffset? lastSyncCreatedAt, TimeZoneInfo zone)` (D16);
  - `bool ShouldMailFailure(IReadOnlyList<LegacyJobStatus> newestFirst)` (D17);
  - `bool SyncRoomOk(long usedMb, long limitMb, long lastCheckMb)` (D15);
  - `bool Large(long? lastCheckMb) => lastCheckMb > 200`.
  - Reuse `ImportWindow` from `LegacyImportRules` for the window; do not copy its hours.

- [ ] **Step 1: Write the failing tests:**
  - `MirrorGuardTests` (`[Theory]` rows):
    - `(100, 90, 10, false, false) → None`
    - `(100, 70, 30, false, false) → TooMany`
    - `(15, 0, 15, false, false) → Empty`
    - `(15, 0, 15, false, true) → None`
    - `(100, 0, 100, true, true) → Skipped`
    - `(1000, 900, 100, false, false) → None` (exactly 10 %)
    - `(1000, 899, 101, false, false) → TooMany`
    - `(150, 130, 20, false, false) → None` (20 is not more than 20)
    - `(0, 0, 0, true, false) → None`
  - `ShadowRulesTests`:
    - `Nightly_due_once_per_window`: zone Cairo. Due at 22:05 with the last sync the night before at 22:01. Not due at 23:00 when the last sync was created at 22:05 the same night. Not due at 21:59 or 06:00. Due at 01:00 when the last sync was created at 21:00 (before the window).
    - `Failure_mail_once_per_streak`: `[F,F] → true`; `[F,F,D] → true`; `[F,F,F] → false`; `[F,D,F] → false`; `[F] → false`; `[F,S,F] → false` (Stopped breaks a streak).
    - `Sync_room`: `(8900, 9216, 100) → true`; `(9200, 9216, 100) → false`; `(9100, 9216, 2000) → false`.
- [ ] **Step 2:** Run `FullyQualifiedName~MirrorGuardTests|FullyQualifiedName~ShadowRulesTests`. Expected: FAIL.
- [ ] **Step 3:** Implement both classes.
- [ ] **Step 4:** Run the same filter. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): removal guard and shadow rules (0.45.0)`.

### Task 3: The importer knows what it could not read, and reads in a snapshot

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Migration/LegacySnapshot.cs`; `server/FourC.Cmms.Tests/Legacy/LegacyKit.cs` (shared helpers).
- Modify:
  - `server/FourC.Cmms.Migration/Legacy.cs`: `Try` (:~210), every load method, and the data classes `LegacyWork` :122, `LegacyData` :149, `LegacyMaterials` :195.
  - `LegacyImporter.cs`: begin and end the snapshot.
  - `LegacyReport.cs`: `bool Snapshot`.
  - `server/FourC.Cmms.Tests/LegacyImporterTests.cs`: use `LegacyKit` instead of its private helpers.
- Test: `server/FourC.Cmms.Tests/LegacyReadTests.cs`.

**Interfaces (produces):**
- `Try<T>(SqlConnection c, string table, Func<Task<T>> f, ISet<string> skippedTables, Action<string>? skipped, CancellationToken ct)`:
  - on a non-cancellation `SqlException` with `c.State == ConnectionState.Open`, it adds `table` (the 4CSQL table name, lower case) and reports as today;
  - when the connection is no longer open, it rethrows.
- `public HashSet<string> Skipped { get; } = new(StringComparer.OrdinalIgnoreCase);` on `LegacyData`, `LegacyWork`, `LegacyMaterials`. A table read inside `StreamStepsAsync` that fails goes into the `LegacyWork` set.
- `public static class LegacySnapshot { public static Task<bool> BeginAsync(SqlConnection c, CancellationToken ct); public static Task EndAsync(SqlConnection c, CancellationToken ct); }` (D11).
- `LegacyKit` (static, in the test project):
  - `TenantAsync(DbContextOptions<CmmsDbContext> options, string? adminEmail = null)` and `ImportAsync(string source, DbContextOptions<CmmsDbContext> options, Guid tenantId, LegacyImportOptions? o = null)`, moved from `LegacyImporterTests`;
  - `ExecAsync(string source, string sql)` runs SQL on the synthetic database;
  - `ReaderAsync(string source) -> Task<string>` creates a login `cmx_ro_<8 hex>` with `db_datareader` only on that database and returns its connection string (`TrustServerCertificate=True`);
  - `Synthetic4Csql.DropAsync` also drops the logins it made.

- [ ] **Step 1: Write the failing tests** in `LegacyReadTests` (`ApiFixture`; each makes its synthetic database and drops it in `finally`):
  - `A_table_that_fails_is_named_as_skipped`: `ExecAsync(src, "DROP TABLE workorderlabor")`; `Legacy.LoadWorkAsync` returns `Skipped` containing `"workorderlabor"` and nothing else; `LoadAsync` returns an empty `Skipped`.
  - `A_closed_connection_is_not_a_skipped_table`: close the connection, then `LoadWorkAsync` throws (`InvalidOperationException` or `SqlException`) instead of returning empty sets.
  - `A_reader_login_can_import`: `ImportAsync(await ReaderAsync(src), …)` finishes with the same counts as an import with the `sa` connection.
  - `Snapshot_is_used_only_when_the_database_allows_it`: with the database's defaults, the report's `Snapshot` is false. After `ALTER DATABASE … SET ALLOW_SNAPSHOT_ISOLATION ON` (run as `sa` on the synthetic database, which is ours), it is true. After the import, `@@TRANCOUNT` on the importer's connection is 0.
- [ ] **Step 2:** Run `FullyQualifiedName~LegacyReadTests`. Expected: FAIL.
- [ ] **Step 3:** Implement; label every `Try` call with its table.
- [ ] **Step 4:** Run `FullyQualifiedName~LegacyReadTests|FullyQualifiedName~LegacyImporterTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): skipped 4CSQL tables are known; snapshot reads (0.45.0)`.

### Task 4: Mirror mode: the book, the Remove stage and top-level records

**Model tier:** strong.

**Files:**
- Create: `server/FourC.Cmms.Migration/MirrorBook.cs`, `server/FourC.Cmms.Migration/MirrorKinds.cs`.
- Modify:
  - `LegacyImporter.cs`: options; a new last stage `"Removing what 4CSQL no longer has"` after the existing stages (:42–46), run only when `Mirror`.
  - `LegacyReport.cs`: removed counts and holds.
  - Where each importer file computes a `LegacyRef` (`LegacyImporter.cs`, `WorkImport.cs`, `PmImport.cs`, `StepImport.cs`, `InventoryImport.cs`): one `book.Seen` call for every 4CSQL row read, before any rule that skips the row.
  - If no shared interface exposes `LegacyRef`, add `public interface ILegacyKeyed { string? LegacyRef { get; } }` in Core and put it on every entity that has the property.
- Test: `server/FourC.Cmms.Tests/MirrorSyncTests.cs`.

**Interfaces:**
- Consumes: `MirrorGuard.Decide` (Task 2); `Skipped` sets (Task 3).
- Produces:
  - `LegacyImportOptions(string ActorName, int BatchSize = ImportBatch.Size, bool Mirror = false, bool ApplyRemovals = false)`.
  - `internal sealed class MirrorBook`:
    - `void Seen(string kind, string legacyRef)`;
    - `void Doomed(string kind, object row)` (surplus child rows found during a pass, removed in the Remove stage);
    - `IReadOnlySet<string> SeenOf(string kind)`;
    - `int SourceCount(string kind)`.
  - `internal static class MirrorKinds`:
    - `record MirrorKind(string Kind, Type Entity, string[] SourceTables)`;
    - `IReadOnlyList<MirrorKind> All` (children first);
    - `bool Never(string legacyRef)` (D8).
    - `Kind` is the report's kind name for that entity (the key `LegacyReport.Counts` already uses).
  - `public sealed record LegacyCount(int Created, int Updated, int Removed = 0)`;
  - `public sealed record LegacyHeld(string Kind, int WouldRemove, string Reason)`, where `Reason` is `"skipped"`, `"empty"` or `"tooMany"`;
  - `LegacyReport`: `List<LegacyHeld> Held`, `bool Mirror`, `void Removed(string kind, int n)`, `void Hold(string kind, int n, MirrorHold reason)`.
- The Remove stage, for each `MirrorKind` in order:
  - candidates are the organization's rows of that entity with a `LegacyRef`, not deleted, whose ref is not in `SeenOf(kind)` and not `Never`, plus the `Doomed` rows of the kind;
  - `cmxCount` is the rows with a ref, `sourceCount` is `SourceCount(kind)`, and `sourceSkipped` means a source table of the kind is in a `Skipped` set;
  - `Decide` then holds the kind (`report.Hold`) or removes the candidates in pages of `BatchSize` through the batcher (`report.Removed`);
  - with `Mirror` false, the Remove stage does not run, nothing is `Doomed` and no `Held` is recorded (normal imports unchanged). The book still records seen refs and source counts on every run, because Task 7's comparison uses them.
- This task covers the kinds with a ref other than work order details, PM and materials: sites, departments, locations, asset categories, assets, asset transfers, trades, failure codes, employees, requests and work orders. Tasks 5 and 6 add theirs to `All`.

- [ ] **Step 1: Write the failing tests** in `MirrorSyncTests` (`ApiFixture`). Each test: synthetic database; `TenantAsync`; a normal `ImportAsync`; `ExecAsync` changes; `ImportAsync` with `new LegacyImportOptions("Sync", Mirror: true)`; asserts; drop. Group assertions to keep the number of databases small.
  - `Deleted_in_4CSQL_is_removed`:
    - delete asset `A120` (and its sibling and transfer rows), work order `W0300`, request (the last one in the file), employee (one not on any work order) and one location with no assets;
    - after the sync each is soft-deleted (`IsDeleted`, through `IgnoreQueryFilters`);
    - `report.Counts["<asset kind>"].Removed == 1`, likewise for each kind;
    - every other record is unchanged.
  - `The_guard_holds_and_apply_removals_lets_through`:
    - delete every row of `worequest` → requests held with `"empty"`, none removed;
    - delete 30 of the 120 assets' rows (and their siblings and transfers) → assets held `"tooMany"`, `WouldRemove == 30`;
    - sync again with `ApplyRemovals: true` → both removed.
  - `A_skipped_table_removes_nothing_even_with_apply_removals`: `DROP TABLE worequest` → requests held `"skipped"`, with and without `ApplyRemovals`; no request removed.
  - `What_did_not_come_from_4CSQL_is_never_touched`:
    - before the sync, add a user with two roles and site access, an invitation, an asset made in CMX (no `LegacyRef`), and link a user to employee `E…` by `Employee.UserId`;
    - in 4CSQL, change that employee's name;
    - after the sync the user, roles, site access and invitation are unchanged, the CMX asset is there, and the employee has the new name and the same `UserId`.
  - `A_code_deleted_and_created_again_comes_back`: delete asset `A119`, sync (removed), insert it again in 4CSQL, sync. A live asset `A119` with `LegacyRef "asset:A119"` exists, the soft-deleted one stays deleted, and the asset count with a ref equals 4CSQL's.
  - `A_row_the_importer_skips_is_not_removed`: pick a row the importer skips with a warning (read the warnings in `LegacyImporter.cs` and `WorkImport.cs`), make an imported record's 4CSQL row hit that rule, and sync. The CMX record stays and the warning is in the report.
  - `Synthetic_refs_stay`: an organization whose import made `site:LEGACY` keeps it after a sync whose source no longer needs it.
  - `A_normal_import_removes_nothing`: the same deletions with `Mirror` false → nothing removed and no `Held`.
- [ ] **Step 2:** Run `FullyQualifiedName~MirrorSyncTests`. Expected: FAIL.
- [ ] **Step 3:** Implement the book, the kinds, the `Seen` calls and the stage.
- [ ] **Step 4:** Run `FullyQualifiedName~MirrorSyncTests|FullyQualifiedName~LegacyImporterTests|FullyQualifiedName~MirrorGuardTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): mirror mode removes what 4CSQL deleted, behind the guard (0.45.0)`.

### Task 5: Mirror mode: work order details

**Model tier:** strong.

**Files:**
- Modify: `server/FourC.Cmms.Migration/WorkImport.cs` (details after :18), `StepImport.cs` (:19), `MirrorKinds.cs`.
- Test: `server/FourC.Cmms.Tests/MirrorWorkTests.cs`.

**Interfaces:**
- Consumes: `MirrorBook`, `MirrorKinds` (Task 4).
- Produces: in mirror mode, for every work order with a `LegacyRef`, including those 4CSQL deleted (their details are surplus):

  | Detail | Key | Mirror |
  |---|---|---|
  | `WorkOrderLabor` | `labor:{WorkorderLaborID}` | update changed fields; remove when gone |
  | `WorkOrderTask` (job tasks) | `jobtask:{AutoId}` | update; remove |
  | `WorkOrderTask` (step results) | `step:{Woelementid}` | update; remove |
  | `WorkOrderStatusChange` | `woaudit:{ID}` | update; remove |
  | `WorkOrderComment` "4CSQL notes" (`NotesAuthor`) | one per work order | text updated in place; removed when 4CSQL's notes are empty |
  | `WorkOrderAssignee` | (work order, employee) | add missing; surplus `Doomed` |
  | `WorkOrderCost` (direct) | none | when 4CSQL's set for the work order differs from CMX's direct costs (compare the multiset of date, description, quantity, unit cost, total), add 4CSQL's set and mark the old rows `Doomed`; costs a person added in CMX, the user and tool costs, are never touched |
  | `WorkOrderAsset` (round assets) | (work order, asset) | add missing; surplus `Doomed` |

  - Each loads in one query per kind (or per page of work orders), keyed by work order. See the per-record cost constraint.
  - Rows without a key count as **seen** through their parent: their removal comes only from `Doomed`. `SourceTables` for these kinds are their 4CSQL tables (`assigntoworkorder`, `direct`, `workorderelements` and the round's table).
  - Outside mirror mode the details behave exactly as today (add-only).

- [ ] **Step 1: Write the failing tests** in `MirrorWorkTests` (one synthetic database for most of them; the work orders W0001–W0100 have details):
  - `Details_follow_4CSQL`:
    - change one labour row's hours, delete another → CMX's hours match and the deleted one is gone;
    - edit one job task's details and delete one → updated and gone;
    - delete one status audit row → gone;
    - change W0002's notes text → the "4CSQL notes" comment reads the new text, still one comment;
    - add an assignee and remove another on W0003 → CMX's assignees match;
    - change one direct cost's quantity on W0004 → CMX's direct costs for W0004 equal 4CSQL's set (same count and totals);
    - add a direct cost to W0005, which already has costs → present after the sync (today it never arrives).
  - `A_cost_made_in_CMX_stays`: add a user cost to W0004 in CMX before the change above. It is still there afterwards.
  - `Details_of_a_deleted_work_order_go_with_it`: delete W0006 and its detail rows in 4CSQL → W0006 soft-deleted, its labour and costs gone, its comment gone.
  - `Step_results_and_round_assets_follow`: change one `workorderelements` result and delete one; remove an asset from a round work order → CMX matches.
  - `Mirror_details_cost_one_scan_per_batch`: count `ChangeTracker.DetectingAllChanges` during the sync. At most the number of batch saves plus 10.
- [ ] **Step 2:** Run `FullyQualifiedName~MirrorWorkTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~MirrorWorkTests|FullyQualifiedName~MirrorSyncTests|FullyQualifiedName~LegacyImporterTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): work order details follow 4CSQL (0.45.0)`.

### Task 6: Mirror mode: PM, stock and purchasing

**Model tier:** strong.

**Files:**
- Modify: `server/FourC.Cmms.Migration/PmImport.cs` (:16), `PmPartsImport.cs`, `InventoryImport.cs` (:18, balances :311–319), `MirrorKinds.cs`, `LegacyImporter.cs` (the recompute after the Remove stage).
- Test: `server/FourC.Cmms.Tests/MirrorStockTests.cs`.

**Interfaces:**
- Consumes: Tasks 4–5.
- Produces:
  - Kinds with a ref, removed when gone:
    - `PmTask` (`pmtask:`), `Meter` (`meter:`), `MeterReading` (`reading:`, also updated), `PmSchedule` (`pm:` and `meterpm:`);
    - `Supplier`, `Store`, `Part` (`stock:`), `StockLevel` (`level:`, also updated), `PurchaseOrder` (`pr:`);
    - `StockTransaction` (`rcv:`, `iss:`, `ret:`, `adj:`, `open:`), whose quantity, cost and date are updated when they differ in mirror mode.
  - Child sets, add missing and surplus `Doomed`:
    - `PmTaskStep`: the whole set is replaced when it differs, for tasks with a ref;
    - `PmTaskPart` (task, part); `SupplierPart` (supplier, part); purchase order lines (purchase order, `LineNumber`; changed lines updated).
  - Part groups (by name) and alternates are never removed.
  - `public static Task RecomputeBalancesAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)` (D10), called by the materials pass as today and again after the Remove stage when it removed or changed any stock transaction.
  - PM schedules take next due dates and counters from 4CSQL in mirror mode. Whatever `DueBackfill` does after the PM pass must not overwrite a 4CSQL value.

- [ ] **Step 1: Write the failing tests** in `MirrorStockTests`:
  - `Pm_follows_4CSQL`: change PM01's next due date and PM02's frequency, delete PM10 → CMX's PM01 due date and PM02 frequency match, PM10 is removed; delete one checklist element of a task → its steps match 4CSQL's.
  - `The_ledger_and_balances_follow`:
    - change one receipt's quantity, delete one issue → the transactions match;
    - each affected part's on-hand balance in CMX equals the ledger total worked out from 4CSQL's remaining rows;
    - a part whose only receipt was deleted reads 0 on hand.
  - `Purchasing_follows`: delete one line of a purchase order and change another's quantity; delete one supplier-part row; delete `pr:` of an order with no receipts → CMX matches.
  - `Levels_follow`: change a part's reorder level in `stockcode_levels` and delete another row → updated and removed.
- [ ] **Step 2:** Run `FullyQualifiedName~MirrorStockTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~MirrorStockTests|FullyQualifiedName~MirrorWorkTests|FullyQualifiedName~MirrorSyncTests|FullyQualifiedName~LegacyImporterTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): PM, stock ledger and purchasing follow 4CSQL (0.45.0)`.

### Task 7: The comparison

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Migration/LegacyComparison.cs`.
- Modify: `LegacyReport.cs`; `LegacyImporter.cs` (build it at the end of every run, mirror or not, after the Remove stage and any balance recompute).
- Test: `server/FourC.Cmms.Tests/LegacyComparisonTests.cs`.

**Interfaces (produces):**
- `public sealed record LegacyComparisonRow(string Key, decimal Source, decimal Cmx, bool Matches)`.
  - Keys, in this order: `sites`, `locations`, `assets`, `people`, `requests`, `workOrders`, `openWorkOrders`, `pmSchedules`, `parts`, `stockOnHand`, `suppliers`, `purchaseOrders`.
- `public sealed record LegacyStockDiff(string Part, decimal Stored, decimal Cmx, decimal Ledger)`.
- `LegacyReport`: `List<LegacyComparisonRow> Comparison`, `List<LegacyStockDiff> StockDiffs` (at most 50, largest difference first), `int StockDiffCount`.
- **Source** counts the distinct refs seen for the kind (`MirrorBook.SourceCount`; the book also runs without `Mirror`, with only counting on).
  - `openWorkOrders` counts the 4CSQL work orders the importer maps to CMX's open statuses (use the importer's own status mapping and CMX's existing open-status set).
- **Cmx** counts the live records of the kind with a `LegacyRef`.
- **Stock:**
  - `Source` is the sum of 4CSQL's stored balance (`stockcode.StockBalance`) over the parts brought, and `Cmx` is the sum of CMX on-hand over parts with a ref.
  - `Matches` is true only when every part agrees within 0.0001.
  - Each disagreeing part adds a `LegacyStockDiff` with 4CSQL's ledger total, which the materials pass already knows.

- [ ] **Step 1: Write the failing tests:**
  - `An_unchanged_source_matches_everywhere`: after the import and an unchanged mirror sync, all 12 rows have `Matches` (if the synthetic database's stored balances already disagree with its ledger on purpose, `stockOnHand` is the one exception, and the test says so), and `Source` equals the synthetic database's own counts: 120 assets, 300 work orders, 80 parts, and for PM schedules (meter schedules included) the number the first import created.
  - `A_held_removal_shows_as_a_difference`: after the "empty requests" hold of Task 4, `requests` has `Source 0`, `Cmx` the old count, and `Matches` false.
  - `A_stored_balance_that_disagrees_is_listed`: pick a part whose stored balance agrees with its ledger before the change (P001 if it does); `UPDATE stockcode SET StockBalance = StockBalance + 5` for it → `stockOnHand.Matches` false, `StockDiffs` holds that part with `Stored − Cmx == 5` and `Ledger == Cmx`.
- [ ] **Step 2:** Run `FullyQualifiedName~LegacyComparisonTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~LegacyComparisonTests|FullyQualifiedName~MirrorSyncTests|FullyQualifiedName~LegacyImporterTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): each import and sync compares CMX with 4CSQL (0.45.0)`.

### Task 8: Link secrets and the link endpoints

**Model tier:** standard.

**Files:**
- Create:
  - `server/FourC.Cmms.Api/Features/Migration/LegacyLinkSecrets.cs`: interface, `AwsLegacyLinkSecrets`, `FolderLegacyLinkSecrets`;
  - `server/FourC.Cmms.Api/Features/Migration/LinkConnection.cs`;
  - `server/FourC.Cmms.Api/Features/Migration/LegacyLinkEndpoints.cs`.
- Modify:
  - `server/FourC.Cmms.Api/FourC.Cmms.Api.csproj`: add `AWSSDK.SecretsManager`. Pick the newest 4.0.x whose `AWSSDK.Core` dependency is the version the existing `AWSSDK.ECS` resolves to (see `obj/project.assets.json` in the Docker test run). Edit the file by hand; the Docker test run restores it.
  - `Program.cs`: register the secrets next to the machine (:115–118). `Import:Runner = Ecs` → AWS, else the folder store under the local imports folder (`BackupStoreSetup`'s path) + `/links`. The machine's own `legacy-import` host must get the same registration (on AWS it reads; locally the compose import service shares the imports folder).
  - `LegacyImportEndpoints.cs`: map the link endpoints on the data-import group; extend `ViewAsync`.
  - `LegacyImportTexts.cs`: the D12 texts, `NeedsPractice` ("Only a practice copy can use another client's link."), `NoOwnLink` ("That client has no live link of its own."), `StopShadowFirst` ("Stop shadow sync first."), `UseSyncNow` ("Use Sync now.").
  - `ClientDeletionWorker.cs`: delete an owned secret and the rows sharing it, before the erase.
- Test: `server/FourC.Cmms.Tests/LinkConnectionTests.cs` (no database), `server/FourC.Cmms.Tests/LegacyLinkTests.cs` (`ApiFixture` with the folder store).

**Interfaces (produces):**
- `public sealed record LegacyLinkDetails(string Server, int Port, string Database, string Login, string Password)`.
- `public interface ILegacyLinkSecrets`:
  - `Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails d, CancellationToken ct)` returns `cmms/legacy-link/{organizationId}`. The AWS store uses `CreateSecret` and, on `ResourceExistsException`, `PutSecretValue`. Value is camelCase JSON. No tags.
  - `Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct)`.
  - `Task DeleteAsync(string secretName, CancellationToken ct)`: `ForceDeleteWithoutRecovery = true`; a missing secret is not an error.
- `public static class LinkConnection`:
  - `string Build(LegacyLinkDetails d)` (D14);
  - `Task<string?> ProbeAsync(SqlConnection c, CancellationToken ct)` returns null or a D12 refusal text (D13, then the 4CSQL table probe that `WorkAsync` uses today);
  - `string Refusal(Exception e)` maps an open failure to a D12 text.
- Routes (group `/api/operator/clients/{id:guid}/data-import`):
  - `GET /link` (Owner and Support): `{ saved, savedAt, savedBy, sharedFrom: { id, name } | null, lastTest, lastUsedAt }`.
    - `lastTest` is the newest TestLink job's view, with its facts for Owners only.
    - `lastUsedAt` is the newest ended Check, Import or Sync with this `LinkId`.
  - `PUT /link` (Owner) `{ server, port, database, login, password }`:
    - server 1–253 characters, port 1–65535 (default 1433), database and login 1–128, password 1–128 (each refusal a validation problem);
    - saves the secret, upserts the row (`SavedAt`, `SavedBy`, `SavedById`; `SharedFromTenantId = null`);
    - operator log `LegacyLinkSaved` (first time) or `LegacyLinkChanged`, with no details in `changes`.
  - `PUT /link/shared` (Owner) `{ fromClientId }` (D4): operator log `LegacyLinkShared`.
  - `DELETE /link` (Owner): refused with `StopShadowFirst` when `ShadowSince != null`; otherwise D4, operator log `LegacyLinkRemoved`.
  - `ViewAsync` gains `link` (the `GET /link` answer) and `shadow: { since, startedBy } | null`.

- [ ] **Step 1: Write the failing tests:**
  - `LinkConnectionTests`:
    - `Build_keeps_any_password`: for passwords `a;b`, `x=y`, `it's`, `say "hi"`, `p;Password=evil`, reading the built string back with `SqlConnectionStringBuilder` gives the same `Password`, `DataSource == "10.0.0.5,1433"`, `Encrypt == Mandatory`, `ApplicationIntent == ReadOnly`, `IntegratedSecurity == false`, `Pooling == false`.
    - `Refusal_texts`: a `SqlException` with number 18456 maps to `LinkLoginFailed`; an `AuthenticationException` maps to `LinkTls`; anything else maps to `LinkUnreachable`. Build `SqlException`s with the reflection helper the test project already has, if any; otherwise test through a thin `int? SqlNumber(Exception)` seam.
  - `LegacyLinkTests`:
    - `Owner_saves_support_sees_only_that_it_exists`: Owner `PUT /link` → 204. The folder store holds the details, and the database row has no column holding the server or password. Support `GET /link` → `saved: true`, `savedAt`, and no `lastTest` facts. Support `PUT /link` → 403.
    - `Nothing_secret_leaks`: after saving server `10.9.8.7`, login `ofoq_ro` and password `S3cret;x`, none of these strings appear in the view JSON, in `OperatorLogs`, or in captured log output (the fixture's log sink).
    - `Use_the_link_of_needs_a_practice_copy`: target not practice → 400 `NeedsPractice`; source without its own link → 400 `NoOwnLink`; practice target → the row shares the source's `SecretName`.
    - `Removing_an_owned_link_removes_its_sharers`: remove the source's link → its secret is gone (`ReadAsync` null) and the practice copy's row is gone. Removing only the practice copy's link leaves the secret.
    - `A_shadow_client_keeps_its_link`: with `ShadowSince` set, `DELETE /link` → 400 `StopShadowFirst`.
    - `Deleting_a_client_deletes_its_secret` (in `ClientDeletionTests`).
- [ ] **Step 2:** Run `FullyQualifiedName~LinkConnectionTests|FullyQualifiedName~LegacyLinkTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the same filter plus `FullyQualifiedName~LegacyImportQueueTests|FullyQualifiedName~OperatorAuthTests`, then `ClientDeletionTests` on its own. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): the live link, kept in Secrets Manager (0.45.0)`.

### Task 9: The machine works from the link

**Model tier:** strong.

**Files:**
- Modify:
  - `server/FourC.Cmms.Api/Features/Migration/ImportMachineWork.cs`:
    - `WorkAsync` :233: a link source replaces download and restore;
    - `RulesAsync`: also for `Sync`;
    - `ImportAsync`: `Mirror` and `ApplyRemovals` for syncs;
    - the `SetupSince` set (:397) for `Sync` too.
  - `LegacyImportRules.cs`:
    - `LastCheckAsync(clientDb, LegacySource source, DateTimeOffset? since, CancellationToken ct)` with `public readonly record struct LegacySource(Guid? BackupId, Guid? LinkId)`;
    - `CanSync(LegacySyncFacts f) -> string?`;
    - `FactsAsync` gains what `CanSync` needs.
  - `LegacyImportEndpoints.cs`:
    - `POST /link/test` (Owner): queue a `TestLink` job, operator log `LegacyLinkTested`;
    - `POST /check` and `POST /import` take `fromLink: bool` beside the backup id, with D5 and D6;
    - the check reports for a link like a backup's.
  - `LegacyImportTexts.cs`: `NotShadow` ("Shadow sync is off for this client."), `NoLink` ("Save the live link first."), `LinkNotChecked` ("Check the data from the live link first.").
- Test: `server/FourC.Cmms.Tests/LinkMachineTests.cs` (`ImportMachineFixture`; the link points at a synthetic database through `LegacyKit.ReaderAsync`).

**Interfaces:**
- Consumes: Tasks 3–8.
- Produces:
  - Machine flow for a job with `LinkId`:
    1. load the link (`IgnoreQueryFilters`, same tenant), or throw a refusal with `LinkGone`;
    2. `ReadAsync` the secret, or `LinkGone`;
    3. open with `LinkConnection.Build`; failures go through `LinkConnection.Refusal`;
    4. `ProbeAsync`;
    5. then by kind:
       - `TestLink` writes `ReportJson` = `LinkFacts`;
       - `Check` imports into the machine's own empty CMX database as today;
       - `Import` runs a normal import;
       - `Sync` runs a mirror import with `ApplyRemovals` from the job.
  - `public sealed record LinkFacts(string SqlVersion, string Edition, string Database, long SizeMb, string? LegacyVersion, bool Snapshot)`, read with `SERVERPROPERTY('ProductVersion')`, `SERVERPROPERTY('Edition')`, `DB_NAME()`, `sys.database_files`, the importer's version read, and `sys.databases.snapshot_isolation_state`.
  - `LegacySyncFacts(bool Active, SubscriptionState State, DateTimeOffset? WentLiveAt, DateTimeOffset? ShadowSince, bool LinkSaved, long UsedMb, long LimitMb, long LastCheckMb)`; `CanSync` refuses, in this order, with `NotWritable`, `AlreadyLive`, `NotShadow`, `NoLink`, then the existing no-room text when `!ShadowRules.SyncRoomOk(...)`.

- [ ] **Step 1: Write the failing tests** in `LinkMachineTests`:
  - `Test_link_reports_the_facts`: Done; `LinkFacts.Database` is the synthetic database's name; `SizeMb > 0`; `Snapshot == false`.
  - `A_writer_login_is_refused`: link with the fixture's `sa` details → Failed, `Error == LinkCanWrite`.
  - `A_wrong_password_fails_cleanly_and_says_nothing_secret`: Failed with `LinkLoginFailed`. Neither the job's `Error`, nor the captured machine log, nor `GET …/data-import` contains the server, the login or the password.
  - `Check_then_import_from_the_link`: import before a check → 400 `LinkNotChecked`; check → Done with `MeasuredMb`; import → Done; the organization has 120 assets and `SetupSince` set; changing the link afterwards makes the import ask for a new check (D5).
  - `A_sync_mirrors_and_counts`: after a link import, delete `W0300` in the source and queue a `Sync` job (shadow on) → Done, the report has `Mirror == true` and the removal, and the comparison matches.
  - `A_sync_that_loses_the_link_removes_nothing`:
    - delete asset `A118` in the source;
    - start a sync and, from the fixture's `observe` hook, kill the reader login's sessions (`KILL`) once the work stage starts (the importer's own stage text);
    - the job ends Failed with `LinkUnreachable`, and A118 is still live in CMX;
    - the next sync removes it.
  - `Mixed_sources_are_refused`: with `ShadowSince` set → backup check 400 `StopShadowFirst`; import from the link 400 `UseSyncNow`; check from the link 202.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-test-import "FullyQualifiedName~LinkMachineTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `cmx-test-import` with `FullyQualifiedName~LinkMachineTests|FullyQualifiedName~ImportMachineTests`, then `cmx-test` with `FullyQualifiedName~LegacyImportQueueTests|FullyQualifiedName~LegacyImportRulesTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): the import machine checks, imports and syncs from the live link (0.45.0)`.

### Task 10: Shadow mode: start, sync now, nightly, stop, Go live

**Model tier:** standard.

**Files:**
- Modify:
  - `LegacyImportEndpoints.cs`: shadow routes; `GoLiveAsync` :418.
  - `LegacyImportScheduler.cs`: `RunOnceAsync` :70 gets `QueueNightlySyncsAsync` before `StartNext`, and `PruneSyncsAsync` after `Announce`; `AnnounceEndedAsync` :227 for syncs (D17).
  - `server/FourC.Cmms.Api/Features/EmailTemplates.cs` (or wherever `LegacyJobEnded` lives): `ShadowSyncFailing`.
- Test: `server/FourC.Cmms.Tests/ShadowSyncTests.cs` (`LegacyImportFixture`, `FakeImportMachine`).

**Interfaces:**
- Consumes: Tasks 2, 8, 9.
- Produces (routes on the data-import group, Owner):
  - `POST /shadow/start`:
    - needs an owned link, a client that is not a practice copy (`LegacyImportTexts.PracticeNoShadow`: "A practice copy can't run shadow sync."), D5's check, `CanImport`, and no open job (409 as `QueueAsync` does);
    - sets `ShadowSince`, `ShadowStartedById` and `ShadowStartedByName`, then queues an `Import` from the link;
    - operator log `ShadowSyncStarted`.
  - `POST /shadow/sync { applyRemovals, final }`:
    - `CanSync`, no open job;
    - queues a `Sync` with `NotBefore` per D15;
    - operator log `SyncNow`, or `FinalSync` when `final`, plus `RemovalsLetThrough` when `applyRemovals`;
    - then `LegacyImportScheduler.Wake()`.
  - `POST /shadow/stop`: `ShadowSince = null`; a `Queued` or `Waiting` sync becomes `Stopped` (a running one goes on); operator log `ShadowSyncStopped`.
  - **Go live**, after today's steps: when the client has a link, D4's removal runs, `ShadowSince = null`, a queued sync becomes `Stopped`, and the operator log records `LegacyLinkRemoved` with reason "Go live".
  - Scheduler:
    - nightly syncs per D16, for every tenant with `ShadowSince != null` that has a link, is active and is not live;
    - D17 and D18.

- [ ] **Step 1: Write the failing tests** in `ShadowSyncTests`:
  - `Start_needs_a_checked_link`: no link → 400 `NoLink`; link without a check → 400 `LinkNotChecked`; after a Done check → 202, an `Import` job with `LinkId` is queued, and `ShadowSince` is set.
  - `Nightly_queues_one_sync_per_client_per_night`:
    - two shadow clients and one with an open import;
    - `RunOnceAsync` at 22:10 Cairo → one `Sync` each for the free two, none for the busy one;
    - again at 22:20 → none new;
    - the busy one's job ends and `RunOnceAsync` runs at 23:00 → its sync is queued;
    - at 21:00 the next day → none.
  - `Sync_now_waits_for_the_night_when_large_unless_final`: last check 250 MB → `NotBefore` is the next 22:00 Cairo; `final: true` → `NotBefore == null`; the operator log has `FinalSync`.
  - `Two_failed_nights_mail_once`: three nightly syncs failing in a row → exactly one `ShadowSyncFailing` e-mail to the starting operator (fixture `Emails`); no per-job e-mail for any sync.
  - `Thirty_syncs_are_kept`: 32 ended syncs → after `RunOnceAsync`, 30 remain (the newest).
  - `Stop_keeps_the_data_and_setup`: `POST /shadow/stop` → `ShadowSince` null, `SetupSince` unchanged, the queued sync `Stopped`; no nightly sync at 22:10.
  - `Go_live_removes_the_link`: Go live on a shadow client → its link row and secret are gone, `ShadowSince` is null, `WentLiveAt` is set, and the PM rule of `SetupStageTests.Go_live_leaves_one_occurrence_due` still holds (one assertion on one schedule).
  - `Go_live_of_a_practice_copy_keeps_the_shared_secret`: the practice row goes, the source's secret stays.
- [ ] **Step 2:** Run `FullyQualifiedName~ShadowSyncTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~ShadowSyncTests|FullyQualifiedName~LegacyImportQueueTests|FullyQualifiedName~SetupStageTests|FullyQualifiedName~ShadowRulesTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): start, sync now, nightly syncs, stop and Go live (0.45.0)`.

### Task 11: What a shadow organization may change

**Model tier:** standard.

**Files:**
- Modify:
  - `server/FourC.Cmms.Api/Features/Subscriptions/SubscriptionGate.cs`: `Standing` :31, `StandingAsync` :101, the flow (:65–95, D19), `ShadowAllowed`, `ShadowRefusal`, `ShadowSupportRefusal`, `ShadowCode = "organization-shadow"`.
  - `AuthEndpoints.cs` :382: `subscription` gains `shadow`, `lastCopyAt` (`FinishedAt` of the newest Done Import or Sync, read only when shadow) and `practice`.
  - `PeopleEndpoints.cs`: `PUT /api/employees/{id:guid}/login { userId }` (`Permissions.PeopleManage`, the validation and audit of the existing update).
  - `server/FourC.Cmms.Core/Tenancy/Subscription.cs` :15: `Writable()` also requires `ShadowSince == null`, so automatic jobs skip a shadow organization even before its first import set `SetupSince`.
  - `ConsoleExcelEndpoints.cs` :40 and :55: refuse shadow clients with `LegacyImportTexts.ShadowNoExcel` ("This client is in shadow sync: its data comes only from 4CSQL. Add the missing data in 4CSQL; it arrives with the next sync.").
  - `ImportEndpoints.cs` `GET /legacy` :51: list `Sync` jobs too, with `kind`, `comparison`, `stockDiffCount` and removed counts; add `shadow: { since, lastCopyAt } | null` around the list. The answer becomes `{ shadow, jobs }`: update the web caller in Task 13.
  - `Localization/ar.json`: the S texts.
- Test: `server/FourC.Cmms.Tests/ShadowStageTests.cs`; new rows in `SubscriptionGatePathTests`; a new test in `SupportRulesTests` and in `ConsoleExcelImportTests`.

**Interfaces (produces):**
- `public static bool ShadowAllowed(PathString path)` (D19).
- `/auth/me` `subscription: { state, endsOn, readOnlyUntil, setup, shadow, lastCopyAt, practice }`.
- `PUT /api/employees/{id}/login` → 204, or 400 "This login is already linked to another person."

- [ ] **Step 1: Write the failing tests:**
  - `SubscriptionGatePathTests` new theory `Shadow_allowed_paths`:
    - true: `/api/users`, `/api/users/1f2e/invite`, `/api/roles/7/columns/assets`, `/api/employees/9a/login`;
    - false: `/api/employees/9a`, `/api/userstuff`, `/api/workorders`, `/api/tech/actions`, `/api/settings`.
  - `ShadowStageTests` (`ApiFixture`; set `ShadowSince` and `SetupSince` by SQL, then `SubscriptionGate.Invalidate`):
    - `A_shadow_organization_refuses_work_changes`: `POST /api/workorders` → 423, `X-Subscription: shadow`, code `organization-shadow`, the first S text; GET still 200.
    - `Shadow_never_answers_setup`: `POST /api/tech/actions` → header `shadow`, never `setup`.
    - `Shadow_without_setup_is_still_look_only`: `ShadowSince` set, `SetupSince` null → 423 `shadow`.
    - `Admins_manage_people_in_shadow`: create a user with a role and site access → 201; change roles → 200; invite → 200 (e-mail queued); sign a device out → 200; `PUT /api/auth/me/email-opt-outs` → 200; `PUT /api/employees/{id}/login` → 204 and the employee's `UserId` is set.
    - `The_full_employee_edit_is_refused`: `PUT /api/employees/{id}` → 423 `shadow`.
    - `Arabic_refusal`: `Accept-Language: ar` → the Arabic first S text.
    - `Read_only_wins_over_shadow`: read-only state → 423 `read-only`.
    - `Automatic_jobs_skip_shadow_organizations`: `ShadowSince` set, `SetupSince` null, a due PM schedule → the PM job and the overdue notifier leave it alone (as `SetupStageTests.Automatic_jobs_skip_organizations_being_set_up` does).
    - `Me_reports_shadow`: `/api/auth/me` → `shadow: true`, `lastCopyAt` = the newest Done sync's `FinishedAt`, `practice: false`.
  - `SupportRulesTests.Shadow_blocks_support_changes_to_work_data`: a visit to a shadow client → `POST /api/workorders` 423 with the second S text; `POST /api/users` 201. `Setup_stage_allows_support_changes` stays as it is (non-shadow).
  - `ConsoleExcelImportTests.Refused_for_a_shadow_client`: `POST …/excel/check` → 400 `ShadowNoExcel`.
  - `ShadowStageTests.Client_admins_see_the_syncs`: `GET /api/import/legacy` → `shadow.since` set and jobs including a `Sync` with its comparison rows; nothing in the answer contains the link's server or login.
- [ ] **Step 2:** Run `FullyQualifiedName~ShadowStageTests|FullyQualifiedName~SubscriptionGatePathTests|FullyQualifiedName~SupportRulesTests|FullyQualifiedName~ConsoleExcelImportTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the same filter plus `FullyQualifiedName~SetupStageTests|FullyQualifiedName~SubscriptionGateTests|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~LocalizationFileTests|FullyQualifiedName~PeopleTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): look-only with people management in shadow organizations (0.45.0)`.

### Task 12: The practice copy sends nothing

**Model tier:** standard.

**Files:**
- Modify:
  - `server/FourC.Cmms.Api/Features/EmailOutbox.cs`: `GateAsync` :541, `PoToSupplierAsync` :422, `NotAllowedAsync` :521.
  - `EmailSenderService.cs` :64–99.
  - `Push.cs` `QueueAsync` :203–222.
  - `ConsoleClientEndpoints.cs`: `PUT /api/operator/clients/{id}/practice { practice }` (Owner; refused for a shadow client with "A client in shadow sync can't be a practice copy."; operator log `PracticeMarked` / `PracticeUnmarked`; `SubscriptionGate.Invalidate`). The console's client view gains `practice`.
  - `Localization/ar.json`: the third S text.
- Test: `server/FourC.Cmms.Tests/PracticeCopyTests.cs`.

**Interfaces (produces):** D20.

- [ ] **Step 1: Write the failing tests** in `PracticeCopyTests` (`ApiFixture`, recorders `Emails` and `Pushes`):
  - `Nothing_is_queued_for_a_practice_copy`: mark practice; assign a work order to a person with a push token (`JobAssignedAsync`'s path); invite a user; request a password reset → no `OutboundEmail` rows and no `PushMessage` rows for the tenant.
  - `Rows_queued_before_are_not_sent`: queue an e-mail, then mark practice, then `EmailSenderService.RunOnceAsync` → the row is `Failed` with "Practice copy: not sent." and `Emails` is empty.
  - `Send_to_supplier_says_practice`: `POST /api/purchase-orders/{id}/send` → the third S text, and the order is not marked sent.
  - `Pm_work_still_happens_in_a_practice_copy`: a live practice copy with a due schedule → `PmGenerator` creates the work order (practice is not a job filter).
  - `Only_owners_mark_practice`: Support → 403; shadow client → 400.
- [ ] **Step 2:** Run `FullyQualifiedName~PracticeCopyTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~PracticeCopyTests|FullyQualifiedName~EmailTests|FullyQualifiedName~PushTests|FullyQualifiedName~PartsReadyPushTests|FullyQualifiedName~ConsoleClientTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): a practice copy sends no e-mail and no push (0.45.0)`.

### Task 13: Web: banners, the phone, People and Settings › Import

**Model tier:** standard.

**Files:**
- Modify:
  - `web/src/subscription.ts` :5, :12–20: type and `subscriptionBanner`.
  - `web/src/components/SubscriptionBanner.tsx`.
  - `web/src/tech/pause.ts`: `stillPaused`, `pausedKey`, new `shadowRefusal`.
  - `web/src/tech/useTech.tsx` `addAll` :346.
  - `web/src/pages/people/PeoplePage.tsx` :65–129: in shadow every field is read-only except Login, and Save calls `PUT /employees/{id}/login`.
  - `web/src/pages/settings/ImportSettings.tsx`: the `{ shadow, jobs }` answer; a "4CSQL sync" card when shadow (last copy, then the syncs with result and comparison table); `LegacyReportView` shows removed counts.
  - `web/src/api/types.ts` (`LegacyImport` gains `kind`, `comparison`, `stockDiffCount`).
  - `web/src/locales/en.json` and `web/src/locales/ar.json` under `subscription` and `import.legacy`. The comparison keys of Task 7 get labels, reusing existing words where they exist.
- Tests: `web/src/subscription.test.ts`, `web/src/tech/pause.test.ts`, `web/src/tech/api.test.ts`, `web/src/pages/settings/ImportSettings.test.tsx`, `web/src/pages/people/PeoplePage.test.tsx` (create it if missing, in the existing `renderHtml` style).

**Interfaces:**
- Consumes: `/auth/me` and `GET /api/import/legacy` (Task 11).
- Produces:
  - `type Subscription = { state; endsOn; readOnlyUntil; setup?: boolean; shadow?: boolean; lastCopyAt?: string | null; practice?: boolean }`.
  - `subscriptionBanner(s, formatDate, inVisit)` precedence:
    1. read-only (as today);
    2. shadow: `subscription.shadowBanner` with `when` formatted as date and time in the organization's zone, or `subscription.shadowBannerNoCopy`, shown in visits too;
    3. setup (as today, hidden in visits);
    4. practice: `subscription.practiceBanner`;
    5. null.
  - `export function shadowRefusal(s?: Subscription | null): string | null` returns `'subscription.shadowPhone'` when `s?.shadow` and the state is not read-only.
  - `addAll` shows `notifications.show({ color: 'orange', message: t(key) })` and returns before `enqueue` when `shadowRefusal(subscription)` is set.
  - `stillPaused` is true for shadow, and `pausedKey` gives `subscription.shadowPhone` for shadow.

- [ ] **Step 1: Write the failing tests:**
  - `subscription.test.ts`:
    - `shadow banner with the last copy`: `{ state: 'Active', setup: true, shadow: true, lastCopyAt: '2026-12-09T20:05:00Z' }` gives the EN text containing "last copy:" and the formatted time; in Arabic it contains "آخر نسخة:".
    - `shadow banner before the first copy`: no `lastCopyAt` gives the no-copy text.
    - `read-only wins over shadow`.
    - `practice banner`: `{ state: 'Active', practice: true }` gives the practice text in both languages.
    - `shadow shows in a visit`: `inVisit = true` still gives the shadow text.
  - `pause.test.ts`:
    - `shadow refuses at once`: `shadowRefusal({ state: 'Active', shadow: true })` is `'subscription.shadowPhone'`, and null for setup only;
    - en and ar `subscription.shadowPhone` contain "4CSQL".
  - `api.test.ts`: `'a change refused in shadow mode is rejected, not paused (0.45.0)'`: a 423 with `X-Subscription: shadow` and title T gives `{ kind: 'rejected', … }` carrying T, never `paused`. The existing setup test stays.
  - `ImportSettings.test.tsx`: with `{ shadow: { since, lastCopyAt }, jobs: [sync with 12 comparison rows, one differing] }`, the HTML has "4CSQL sync", the last copy time, the 12 row labels, and one "Differs".
  - `PeoplePage.test.tsx`: in shadow the name input is disabled and the Login select is not.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web subscription pause api ImportSettings PeoplePage`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web` (all web tests). Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): banners, a look-only phone, linking logins and the sync list (0.45.0)`.

### Task 14: Web: the console's Live link and Shadow sync

**Model tier:** standard.

**Files:**
- Modify:
  - `web/src/operator/dataImport.ts`: types (`LegacyLinkView`, `ShadowView`, kinds `TestLink` and `Sync`, report `held`, `comparison`, `stockDiffs`) and pure helpers.
  - `web/src/operator/DataImportSection.tsx`: `DataImportBody` :100; the Go live part :155; the Import part :190.
  - The mirrored refusal texts in `dataImport.ts` (:27–34) for the new `LegacyImportTexts`.
  - The console client page: a Practice switch (Owner) beside the client's other settings.
  - The operator activity labels for the new operator-log actions, if the console maps them.
- Tests: `web/src/operator/dataImport.test.ts`, `web/src/operator/screens.test.tsx`.

**Interfaces:**
- Consumes: Tasks 8–10, 12.
- Produces:
  - Pure helpers in `dataImport.ts`:
    - `comparisonRows(report): { key: string; label: string; source: number; cmx: number; matches: boolean }[]`;
    - `heldLines(report): string[]`, e.g. "Requests: 15 not removed (4CSQL returned none)" / "(4CSQL couldn't be read)" / "(more than 10 % at once)";
    - `goLiveWarning(view): string | null` gives "The last sync's comparison differs on: Requests, Assets." when the newest Done sync's non-stock rows differ, otherwise null;
    - `canStartShadow(view): boolean`.
  - **Live link part:**
    - Owner: the form (server, port 1433, database, login, password; the password field is always empty and says "Saved; type a new one to change it" once saved); Save; Test link (with the latest test's facts or error); Remove;
    - for a practice client: "Use the link of" with a client select instead of the form;
    - Support: "A live link is saved (date). Last used: date." and nothing else.
  - **Source choice** in Check and Import: "Backup file" or "Live link" (when saved).
  - **Shadow sync part** (Owner buttons; Support sees the state):
    - Start shadow sync; Sync now; Sync now and apply removals (confirm: "Records that 4CSQL no longer has will be removed from CMX this time, even past the safety limits."); Final sync (confirm: "Runs now, even at a busy hour. Stop entries in 4CSQL first."); Stop shadow sync;
    - "Shadow since <date>, started by <name>";
    - the last 30 syncs (time, trigger, result) with the selected one's report: counts with Removed, `heldLines`, comparison table, stock differences.
  - **Go live** confirm shows `goLiveWarning` when set.

- [ ] **Step 1: Write the failing tests:**
  - `dataImport.test.ts`: `comparisonRows` keeps the 12 keys in order with English labels; `heldLines` renders each reason; `goLiveWarning` is null when only `stockOnHand` differs and names the rows otherwise; `canStartShadow` is false without a Done link check newer than `savedAt`.
  - `screens.test.tsx`:
    - Owner view with a saved link shows "Test link" and "Remove";
    - Support view shows "A live link is saved" and no input and no buttons;
    - a practice client shows "Use the link of";
    - a shadow client shows "Sync now" and the sync list.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web operator`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web` (all), then commit and run `BRANCH=feature/shadow-sync $H/cmx-web-build`. Expected: PASS and a clean build.
- [ ] **Step 5:** Commit `feat(shadow): Live link and Shadow sync in the console (0.45.0)`.

### Task 15: Infrastructure: peering and secret permissions

**Model tier:** standard.

**Files:**
- Modify:
  - `infra/aws/cmms.yml`: parameters, condition, four resources, two policy statements.
  - `.github/workflows/deploy-aws.yml`: four variables to parameters, in the pattern of the existing optional ones (e.g. `CMMS_MAIL_ALLOWED_ORGS` :56, :419).
  - `docs/DEPLOY_AWS.md`.
- Test: `WT=$WT $H/cmx-lint`; any test reading `cmms.yml` (grep the test project for `cmms.yml`).

**Interfaces (produces):**
- Parameters, `Default: ""`, each with an `AllowedPattern` that also accepts empty:
  - `LegacyVpcId` (`^(vpc-[0-9a-f]+)?$`);
  - `LegacyVpcCidr` (an IPv4 CIDR or empty);
  - `LegacyRouteTableId` (`^(rtb-[0-9a-f]+)?$`);
  - `LegacySqlSecurityGroupId` (`^(sg-[0-9a-f]+)?$`).
- Condition `HasLegacyNetwork`: all four non-empty.
- Resources under that condition (use the stack's real logical names for the VPC, the public route table and the machine's group):
  - `LegacyPeering` (`AWS::EC2::VPCPeeringConnection`: the CMX VPC to `LegacyVpcId`, tag `Name: cmms-legacy`). Confirm with the AWS documentation (`aws___search_documentation`) that a same-account, same-region peering made by CloudFormation needs no `PeerRoleArn` and is accepted; if it is not, stop and report.
  - `LegacyRoute` (`AWS::EC2::Route`): the public route table, `LegacyVpcCidr` → the peering.
  - `LegacyReturnRoute` (`AWS::EC2::Route`): `LegacyRouteTableId`, `VpcCidr` → the peering.
  - `LegacySqlIngress` (`AWS::EC2::SecurityGroupIngress`): `GroupId: LegacySqlSecurityGroupId`, tcp 1433–1433, `SourceSecurityGroupId` = the import machine's group, description "CMX import machine (shadow sync)", `DependsOn: LegacyPeering`.
- IAM:
  - `TaskRole` (:839) gets `secretsmanager:CreateSecret`, `PutSecretValue`, `DeleteSecret`, `DescribeSecret` on `arn:${AWS::Partition}:secretsmanager:${AWS::Region}:${AWS::AccountId}:secret:cmms/legacy-link/*`.
  - `ImportTaskRole` (:904) gets `secretsmanager:GetSecretValue` on the same.
  - The app never reads a secret's value.
- Variables `CMMS_LEGACY_VPC_ID`, `CMMS_LEGACY_VPC_CIDR`, `CMMS_LEGACY_ROUTE_TABLE_ID`, `CMMS_LEGACY_SQL_SG_ID`. Empty means no network change. Their values are set by the owner at rollout, never in code.

- [ ] **Step 1:** Write the template change.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-lint`. Expected: no errors (warnings as before the change).
- [ ] **Step 3:** In `docs/DEPLOY_AWS.md`: the four variables, what they create, the values found for the 4CSQL Database Server on 8 Dec 2026 (VPC `vpc-e19d0489`, `172.31.0.0/16`, route table `rtb-153c767d`, group `sg-00441677c9abf2f78`), and that setting them is the owner's approved infrastructure change.
- [ ] **Step 4:** Run the lint again and any test that reads the template. Expected: PASS.
- [ ] **Step 5:** Commit `feat(shadow): optional peering to the 4CSQL VPC and secret permissions (0.45.0)`.

### Task 16: Docs, runbook and changelog

**Model tier:** cheap.

**Files:**
- Create: `docs/SHADOW_SYNC.md`.
- Modify: `CHANGELOG.md` (`## [0.45.0] - <release date>` at the top); the 0.29.7 4CSQL import doc (find it by grepping `docs/` for "import machine") with a link to the new one; `docs/ROADMAP.md`; `docs/TECHNICIAN_APP.md` (look-only in shadow).

- [ ] **Step 1:** Write `docs/SHADOW_SYNC.md` for CWorks:
  - what shadow sync is and is not;
  - the network (the four variables; port 1433 only from the import machine);
  - the read-only login, as SQL the owner runs on the client's SQL Server with the owner's OK:
    - SQL Server 2012 and later: `CREATE LOGIN [cmx_shadow] WITH PASSWORD = '<strong password>', CHECK_POLICY = ON, DEFAULT_DATABASE = [<4CSQL database>]; USE [<4CSQL database>]; CREATE USER [cmx_shadow] FOR LOGIN [cmx_shadow]; ALTER ROLE [db_datareader] ADD MEMBER [cmx_shadow];`
    - older servers: `EXEC sp_addrolemember 'db_datareader', 'cmx_shadow';`
    - Test link refuses any login that can write;
  - saving and testing the link and what each D12 message means;
  - the check, starting shadow sync, nightly reports and the comparison, the removal guard and "apply removals";
  - what the client's people can do;
  - the practice copy (Practice switch first, then "Use the link of", a check, an import, then Go live; people created with passwords and different e-mails; nothing is sent);
  - switch day (the spec's §7 steps);
  - limits and what to do when a sync fails.
- [ ] **Step 2:** `CHANGELOG.md` in plain words: the migration `ShadowSync0450` (additive; `BackupId` made nullable), the new package, the new console routes, the four optional deploy variables, no new permission and no change for organizations without shadow or practice.
- [ ] **Step 3:** Run `FullyQualifiedName~ApiDocsTests|FullyQualifiedName~LocalizationFileTests|FullyQualifiedName~ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 4:** Commit `docs(shadow): shadow sync runbook and the 0.45.0 changelog (0.45.0)`.

---

## Real-data check (the controller's release gate after Task 16; not an implementer task)

On the throwaway (`cmx036-*` helpers) with the restored 4CSQL copies of MEG and EGA as **live sources** (local copies, never a client's server). Create a read-only login on each copy as in `docs/SHADOW_SYNC.md`.

1. **Link and check:** save and test the link to the MEG copy (facts shown; the `sa` login is refused). Check: time and measured size.
2. **First import and an unchanged sync:**
   - time both;
   - the unchanged sync reports no removals and nothing held;
   - every comparison row matches except possibly stock (note MEG's stock differences: the open question from 0.29.7).
   - A MEG sync above 20 minutes is a finding; above 45 minutes is alarming.
3. **Changes in the copy:** delete 5 work orders (with details), edit a labour row, add a direct cost to a work order that has costs, change a PM's next due date, delete 30 % of one small table. Sync. The changes arrive, the 30 % deletion is held with "tooMany", and "apply removals" lets it through.
4. **4CSQL not blocked:** during a sync, run a writing transaction on the copy every second (an `UPDATE` on `workorders`). Without snapshot: the worst wait above 5 s is a finding. With `ALLOW_SNAPSHOT_ISOLATION ON` on the copy: no wait.
5. **Memory:** the machine process's peak during the MEG sync. Above 6 GB is a finding (the task has 8 GB with the SQL container).
6. **Shadow look-only:** sign in as a client admin of the shadow throwaway. The banner shows in English and Arabic (screenshots for the owner). A work order edit is refused with the text. Inviting a user and linking a login to an employee work. On `/tech` in Chrome, a change is refused at once and the queue stays empty.
7. **Practice copy:** create it with "Use the link of", import, Go live. Assign a work order and send a purchase order: no e-mail or push rows. PM work orders are made.
8. **Go live of the shadow throwaway:** the link and its local secret file are gone, and one work order is created for each PM schedule due.
9. **Logs:** no exceptions; grep the API and machine logs and the jobs table for the copy's server name, the login and the password: no match.

Owner checklist items to carry: approve and set the four network variables (then a deploy); create the read-only login on the Database Server for OFOQ Midar's database and give its name; check the Arabic texts; the separate card "Lock down the 4CSQL servers' internet exposure".
