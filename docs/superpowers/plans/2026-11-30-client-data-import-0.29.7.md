# CMX 0.29.7 Client Data Import Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** CWorks Owners move a client off 4CSQL from the console: upload the client's `.bak`, check it, import it into a trial or the real organization (large imports at night), keep the organization in a setup stage until **Go live**, and run the Excel import for the client. Every other client keeps working, and the database stays under the Express 10 GB cap.

**Architecture:**
- **The importer becomes a library**, `FourC.Cmms.Migration`. The command-line program wraps it, and the app references it.
- **A short-lived Fargate task does the work** (the "import machine"). It runs SQL Server Express beside the app image started with `legacy-import --job <id>`. It restores the backup, and then either imports into an empty scratch CMX database (a check) or into the live organization (an import). It reports progress through a `LegacyImportJob` row.
- **The app's part is small.** It signs S3 multipart uploads, and a scheduler starts one job at a time (large imports wait for the night window) and watches heartbeats. It also adds the setup stage (a `Tenant.SetupSince` flag read by the write gate and by `Writable()`), Go live, and deletion in background batches.
- **Making room:** page compression on the biggest tables, and one activity line per import.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, Dapper (importer), AWSSDK.S3 and AWSSDK.ECS, xUnit + `SkippableFact` against SQL, React 19 + Mantine 8 + react-query, Vitest (no DOM: pure functions, `renderHtml`, source scans), CloudFormation (`infra/aws/cmms.yml`), docker compose.

**Spec:** `docs/superpowers/specs/2026-11-30-client-data-import-0.29.7-design.md`, approved by the owner on 30 Nov 2026. It records decisions D1–D7 and fourteen **(my call)** items. Read sections 2, 3 and 6 before any task.

## Global Constraints

**Numbers (from the spec; the settings are read from configuration with these defaults):**

| Setting | Default | Meaning |
|---|---|---|
| `Import:DatabaseLimitMb` | `9216` | Data size an import may not take the database past. |
| `Import:LargeImportMb` | `200` | A check measuring more than this makes the import "large". |
| `Import:NightStart` / `Import:NightEnd` | `22:00` / `06:00` | Night window, in `Import:NightTimeZone`. |
| `Import:NightTimeZone` | `Africa/Cairo` | |
| `Import:MaxRunHours` | `8` | A run is stopped after this. |
| `Import:Runner` | `Poll` | `Ecs` on AWS; `Poll` locally (the compose import machine picks jobs up). |
| `Import:Bucket` | empty | The imports bucket; empty = backups kept on disk under `Import:LocalDir` (default `/data/imports`). |

- Backups: `.bak` only, at most **15 GB** (16,106,127,360 bytes). S3 parts of **100 MB** (local disk parts of 16 MB). Signed part links last **1 hour**.
- The imports bucket deletes objects **7 days** after upload and unfinished uploads after **1 day**. It has no versioning and no replication.
- Machine: **2 vCPU, 8 GB, 60 GB** of temporary disk. Heartbeat every **30 s**. A job silent for **10 minutes** has failed, and one still `Starting` after **15 minutes** has failed.
- Importer transactions: at most **`ImportBatch.Size` = 2,000** rows per save.
- **One** 4CSQL check or import starts at a time, across all clients.

**Exact client-facing copy** (server texts need `server/FourC.Cmms.Api/Localization/ar.json` entries; web keys need `en.json` and `ar.json`; `locales.test.ts` enforces this):

| Where | English | Arabic |
|---|---|---|
| Write refused during setup (423, code `organization-setup`) | "CWorks is moving your data from 4CSQL, so nothing can be changed yet." | "تنقل CWorks بياناتك من 4CSQL، لذلك لا يمكن تغيير أي شيء بعد." |
| `subscription.setupBanner` | "CWorks is moving your data from 4CSQL. You can look around; changes open when CWorks finishes." | "تنقل CWorks بياناتك من 4CSQL. يمكنك الاطلاع على كل شيء، وستُتاح التعديلات عندما تنتهي CWorks." |
| `import.legacy.title` | "Moved from 4CSQL" | "نُقلت من 4CSQL" |
| `import.legacy.report` | "Report" | "التقرير" |
| `activity.actions.ImportedFrom4CSQL` | "Imported from 4CSQL" | "استيراد من 4CSQL" |
| `activity.actions.WentLive` | "Went live on CMX" | "بدء العمل على CMX" |

**Exact console copy** (English only, plain strings):

| Constant | Text |
|---|---|
| `ChooseBackup` | "Choose a SQL Server backup (.bak) of up to 15 GB." |
| `CheckFirst` | "Check this backup first." |
| `NotWritable` | "This client is read-only or suspended, so nothing can be imported." |
| `AlreadyLive` | "This client is live, so 4CSQL imports are closed." |
| `HasWorkData` | "This client already holds work data, so a 4CSQL import can't start here. Use a new organization." |
| `NoRoom` | "This import needs about {0} GB; the database has {1} GB left under its limit." (one decimal) |
| `AlreadyQueued` | "A check or import is already waiting or running for this client." |
| `NotABackup` | "This file isn't a SQL Server backup." |
| `Not4Csql` | "This backup doesn't look like a 4CSQL database." |
| `RestoreFailed` | "SQL Server couldn't open this backup: {0}" |
| `TooLong` | "This run took longer than 8 hours and was stopped. Whatever was saved stays; run the import again to finish it." |
| `MachineSilent` | "The import machine stopped answering. Whatever was saved stays; run the import again to finish it." |
| `MachineNoStart` | "The import machine didn't start. Try again." |
| `NotInSetup` | "This client isn't being set up." |
| `WaitForImport` | "Wait for the running import to finish first." |
| Web status line | "Waiting for another import to finish" · "Large import: waits for the night window, starts at {time}" |

**Rules decided in this plan (state them in the report):**
- **Go live's one work order per schedule** is made by the next hourly PM run, not inside the Go live request. Go live itself only moves each late schedule to its last occurrence on or before today (MEG has 2,352 schedules).
- **The security policy** adds the imports bucket's address to `connect-src` on every page when `Import:Bucket` is set, not only on `/operator`. The console is reached by client-side navigation in the same app, which keeps the first page's policy. The bucket only accepts signed requests.
- **The operator's e-mail** is queued by the app's scheduler when it sees a job end (`NotifiedAt`), so the machine needs no e-mail code.

**Logs:** CloudWatch lines carry job ids, stages, timings and counts only. No connection strings, passwords, e-mail or IP addresses, record numbers or warnings (the 0.29.0 rule).

**Tests:** run them one at a time; the Mac's SQL container runs out of memory under parallel suites.
- Server: `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/client-import-0.29.7 /Users/mohamedfahmy/Projects/cmx-helpers/cmx-test "FullyQualifiedName~<Class>"`
- Web: `WT=… /Users/mohamedfahmy/Projects/cmx-helpers/cmx-web <pattern>`
- Migration: `WT=… /Users/mohamedfahmy/Projects/cmx-helpers/cmx-ef ClientDataImport`
- Infra: `WT=… /Users/mohamedfahmy/Projects/cmx-helpers/cmx-lint`
- Full gate before the release: `WT=… bash /Users/mohamedfahmy/Projects/cmx-helpers/gate.sh`, then read `gate.log`.
- Test classes follow `BranchAccessTests`: `public class XTests(ApiFixture fx) : IClassFixture<ApiFixture>`, `[SkippableFact]`, `Skip.IfNot(fx.Enabled, …)`, with the `Loop` helpers (`OrgAsync`, `Ok`, `Bad`, `Id`). Console tests follow the existing console tests' operator sign-in helper.
- A new filter lift must pass `GuardFilterLiftTests`. Add an allow-list line only with a reason.

**Process:** commits go on `feature/client-import-0.29.7` only, with the trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push, merge or release without the owner's OK. 0.30.0 rebases onto main after this merges, so keep to the one migration (`ClientDataImport`).

## Review Focus

1. **A backup that isn't a usable 4CSQL database:** another product's `.bak`, a 4CSQL backup with tables missing, or a SQL Server 2005 file. The check fails with `NotABackup`, `Not4Csql` or `RestoreFailed`, and nothing reaches the live database. Tests in Task 8.
2. **An upload that stops half-way** (tab closed, network lost). The backup stays `Uploading` and can't be checked. A new upload aborts it and replaces it, and nothing is left open. Test in Task 6.
3. **Two Owners pressing Check or Import at the same time**, or one double-click. Only one job is queued, and the second gets `AlreadyQueued`. Test in Task 7.
4. **A client suspended, deleted or set live while its large import waits for the night.** At start the rules are checked again, and the job fails with the rule's message and writes nothing. Test in Task 8.
5. **The app restarting (a deploy) while a machine runs.** The scheduler doesn't start a second machine for a `Starting` or `Running` job, and the job carries on. Test in Task 7.

## File map

| Area | Files |
|---|---|
| Importer engine | `server/FourC.Cmms.Migration/` (new: moved importer files + `LegacyImporter.cs`, `LegacyReport.cs`, `ImportBatch.cs`); `server/FourC.Cmms.LegacyImport/Program.cs` (thin CLI) |
| Model | `Core/Tenancy/Tenant.cs`, `Core/Tenancy/Subscription.cs`, `Core/Imports/LegacyBackup.cs`, `Core/Imports/LegacyImportJob.cs`, `Core/Platform/ClientDeletion.cs`, `Core/Common/Entity.cs`, `Core/Data/CmmsDbContext.cs`, migration `ClientDataImport` |
| App | `Api/Features/Migration/` (new: `LegacyImportRules.cs`, `BackupStore.cs`, `LegacyImportEndpoints.cs`, `LegacyImportScheduler.cs`, `ImportMachine.cs`, `LegacyImportCommand.cs`, `ImportMachineWork.cs`, `ConsoleExcelEndpoints.cs`); `Api/Features/ClientDeletionWorker.cs`; edits to `SubscriptionGate.cs`, `PmGenerator.cs`, `OrganizationEraser.cs`, `ConsoleClientEndpoints.cs`, `AuthEndpoints.cs`, `ImportJobs.cs`, `ImportEndpoints.cs`, `ActivityEndpoints.cs`, `DatabaseSize.cs`, `SecurityHeaders.cs`, `EmailTemplates.cs`, `Program.cs` |
| Web, console | `web/src/operator/dataImport.ts`, `backupUpload.ts`, `DataImport.tsx` (new); `ClientPage.tsx`, `clients.ts`, `ClientsPage.tsx`, `DeletionsPage.tsx` |
| Web, client | `web/src/subscription.ts`, `components/SubscriptionBanner.tsx`, `tech/pause.ts`, `pages/settings/ImportSettings.tsx`, `locales/en.json`, `locales/ar.json` |
| Infra, local | `infra/aws/cmms.yml`, `docker-compose.yml`, `.github/workflows/deploy-aws.yml` (no change expected; check) |
| Docs | `docs/LEGACY_MIGRATION.md`, `docs/CLIENT_CONSOLE.md`, `docs/DEPLOY_AWS.md`, `docs/SECURITY_AND_BACKUPS.md`, `CHANGELOG.md` |

---

### Task 1: The importer as a library, with a synthetic 4CSQL database

**Files:**
- Create: `server/FourC.Cmms.Migration/FourC.Cmms.Migration.csproj` (class library, references Core; Dapper, Microsoft.Data.SqlClient), `LegacyImporter.cs`, `LegacyReport.cs`, `ImportBatch.cs`
- Move (`git mv`, add `namespace FourC.Cmms.Migration;`): `Legacy.cs`, `WorkImport.cs`, `PmImport.cs`, `StepImport.cs`, `InventoryImport.cs`, `PmPartsImport.cs`, `PmPartsRules.cs`, `RoundImport.cs`
- Modify: `server/FourC.Cmms.LegacyImport/Program.cs` (options + print only), its csproj (reference Migration), `server/FourC.Cmms.slnx`, `server/FourC.Cmms.Api/FourC.Cmms.Api.csproj` (reference Migration), `server/FourC.Cmms.Tests/FourC.Cmms.Tests.csproj` (drop the two `Compile Include` links, reference Migration)
- Create: `server/FourC.Cmms.Tests/Legacy/Synthetic4Csql.cs` + `server/FourC.Cmms.Tests/Legacy/synthetic-4csql.sql` (embedded resource), `server/FourC.Cmms.Tests/LegacyImporterTests.cs`

**Interfaces:**
- Produces:
  - `LegacyImporter.RunAsync(SqlConnection legacy, DbContextOptions<CmmsDbContext> target, Guid tenantId, LegacyImportOptions options, IProgress<LegacyProgress>? progress, CancellationToken ct) → Task<LegacyReport>`. It never runs migrations and never creates a tenant.
  - `record LegacyImportOptions(string ActorName, int BatchSize = ImportBatch.Size)`.
  - `static class ImportBatch { public const int Size = 2000; }`.
  - `record LegacyProgress(string Stage, int Step, int Steps, long Done, long Total)`.
  - `LegacyImporter.Stages`: 12 names, in this order: "Reading 4CSQL", "Sites and locations", "Assets", "Transfers", "People and requests", "Work orders", "Work order details", "PM", "PM steps", "Parts and stock", "PM parts", "Lists".
  - `sealed class LegacyReport { SortedDictionary<string, LegacyCount> Counts; List<string> Warnings; string? LegacyVersion; double Seconds; Created(string); Updated(string); Warn(string) }`, with `record LegacyCount(int Created, int Updated)`. It round-trips through `System.Text.Json`.
  - `Synthetic4Csql.CreateAsync(string serverConnectionString) → Task<string>` (a new database's connection string) and `Synthetic4Csql.DropAsync(string)`.

- [ ] **Step 1: Write the synthetic 4CSQL script.** It creates every table and column that `Legacy.cs` reads, with the same names and types. Rows:
  - 2 sites, 3 departments (one sharing a code with a location), 6 locations, 2 categories, 120 assets (one with a parent, one with nameplate 1 filled);
  - 5 employees, 150 requests, 300 work orders, with labour, assignees, costs, tasks, notes and status audit rows on 100 of them; one work order whose asset is at another location;
  - 10 PM schedules (one multi-asset round across 2 sites), checklist steps, 2 meters with readings;
  - 3 stores, 80 parts, 200 stock transactions (one transfer), 2 suppliers, 1 purchase order.
  Use loops for the bulk rows, and Arabic text in one description.
- [ ] **Step 2: Write the failing tests** in `LegacyImporterTests`:
  - `Imports_the_synthetic_database`: create a tenant with `TenantProvisioning.CreateAsync`, run the importer, and assert:
    - `report.Counts["Asset"].Created == 120` and `report.Counts["Work order"].Created == 300`;
    - the round is split into 2 (`report.Warnings` contains "its assets are in 2 sites");
    - the cross-location work order keeps its asset;
    - the Arabic description is intact.
  - `Progress_reports_every_stage_in_order`: the reported stages equal `LegacyImporter.Stages`.
  - `Report_round_trips_through_json`.
- [ ] **Step 3: Run them** with the Server command and `LegacyImporterTests`. Expected: FAIL, because `LegacyImporter` doesn't exist.
- [ ] **Step 4: Move the importer.** Move the code into `FourC.Cmms.Migration`. `Program.cs`'s top-level body becomes `LegacyImporter.RunAsync`; `Report` becomes `LegacyReport`; helpers (`Trunc`, `MapStatus` …) become private statics. Progress is reported at each stage start and every batch.
  - The CLI keeps its options and output byte for byte, including `--create-tenant` (which still migrates first) and `--dry-run`.
  - The dry run keeps its one transaction and is documented as command-line only.
- [ ] **Step 5: Run `LegacyImporterTests`, `RoundImportTests` and `PmPartsRules` tests.** Expected: PASS. Then run `dotnet run --project server/FourC.Cmms.LegacyImport` with no arguments. Expected: the usage text.
- [ ] **Step 6: Commit** `feat(0.29.7): the 4CSQL importer as a library, with a synthetic 4CSQL database for tests`.

### Task 2: Small transactions, re-runs that finish the job, one activity line per import

**Files:** Modify the Migration project's `LegacyImporter.cs`, `WorkImport.cs`, `StepImport.cs`, `InventoryImport.cs` and `PmImport.cs`; `Core/Common/Entity.cs`; `Core/Data/CmmsDbContext.cs`; `Api/Features/ActivityEndpoints.cs`. Test: `server/FourC.Cmms.Tests/LegacyImporterTests.cs`, `ActivityEndpointsTests` (or the existing activity test class).

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `ITenantContext.RecordsChanges => true` (a default member); `FixedTenantContext(…, bool recordsChanges = true)`. When it is false, `SaveChangesAsync` builds no per-record audit entries. Hand-written `AuditLog` entries still save.
  - The importer's context is `FixedTenantContext(tenantId, null, options.ActorName, "Import", recordsChanges: false)`. At the end the importer writes one `AuditLog.Event(db, "Organization", tenantId, "ImportedFrom4CSQL", new { counts, by = options.ActorName, minutes })`.

- [ ] **Step 1: Write the failing tests:**
  - `Every_save_writes_at_most_the_batch_size`: a `SaveChangesInterceptor` in the test counts the added and modified entries per save. Run with `BatchSize: 50`, and assert that every save has ≤ 50 entries.
  - `Rerun_after_a_stop_matches_a_clean_run`:
    1. Cancel the token when progress reports "Work order details".
    2. Run again into the same tenant.
    3. Compare the per-table row counts (`OrganizationEraser.CountsAsync`) with a clean run into a second tenant. They are equal.
  - `Rerun_with_the_same_backup_adds_nothing`: the counts are unchanged and `report.Counts` shows only updates.
  - `One_activity_line_per_import`: the tenant's `AuditEntries` count is exactly 1, with action `ImportedFrom4CSQL`.
  - `A_record_with_no_history_shows_imported_from_4csql`: `ActivityEndpoints.ListAsync` filtered to one imported asset returns one row, with action `ImportedFrom4CSQL`, source `Import` and the asset's `CreatedAt`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement the batching.** Every collection the importer saves is flushed every `options.BatchSize` rows (reuse `WorkImport`'s `FlushAsync` pattern), and the change tracker is detached after each flush.
  - Any set-based statement that touches more than 2,000 rows (`ExecuteUpdate`/`ExecuteDelete`/raw SQL) is chunked by key.
- [ ] **Step 4: Make re-runs finish the job.** Every child row the importer writes gets a `LegacyRef` from its 4CSQL key (`labor:<id>`, `direct:<id>`, `jobtask:<id>`, `woaudit:<id>`, `note:<wo>`; an assignee is matched by work order + employee). `NewWo` becomes "a work order whose child of this kind with this key isn't there yet".
  - Keep `LegacyReport` counts honest: a child that already exists is neither created nor updated.
- [ ] **Step 5: Implement the context flag, the summary line and the history row.** For the history row: when a single-record `ListAsync` page is empty and the record's entity has a `LegacyRef`, it returns one synthetic row (action `ImportedFrom4CSQL`, source `Import`, user "4CSQL", time = `CreatedAt`).
- [ ] **Step 6: Run `LegacyImporterTests` and the activity tests.** Expected: PASS.
- [ ] **Step 7: Commit** `feat(0.29.7): importer saves in small batches, finishes on a re-run, writes one activity line`.

### Task 3: Data model, the one migration and compression

**Files:** Modify `Core/Tenancy/Tenant.cs`, `Core/Tenancy/Subscription.cs`, `Core/Platform/ClientDeletion.cs`, `Core/Data/CmmsDbContext.cs`. Create `Core/Imports/LegacyBackup.cs`, `Core/Imports/LegacyImportJob.cs`, and the migration `ClientDataImport`. Test: `server/FourC.Cmms.Tests/ClientDataImportModelTests.cs`.

**Interfaces:**
- Produces:
  - `Tenant.SetupSince : DateTimeOffset?` and `Tenant.WentLiveAt : DateTimeOffset?`.
  - `TenantQueries.Writable()` also requires `SetupSince == null`.
  - `LegacyBackup : Entity, ITenantOwned`:
    - `{ TenantId, StorageKey (300), FileName (200), Bytes (long), UploadId (500)?, Status : LegacyBackupStatus { Uploading, Ready, Removed } }`;
    - `{ UploadedBy (200), OperatorId?, StartedAt, ReadyAt?, RemovedAt? }`.
  - `LegacyImportJob : Entity, ITenantOwned`:
    - `{ TenantId, BackupId, Kind : LegacyJobKind { Check, Import }, Status : LegacyJobStatus { Queued, Waiting, Starting, Running, Stopping, Done, Failed, Stopped } }`;
    - `{ StartedBy (200), OperatorId?, CreatedAt, NotBefore?, StartedAt?, HeartbeatAt?, FinishedAt?, NotifiedAt? }`;
    - `{ Stage (100)?, Step, Steps, Done (long), Total (long), ReportJson?, MeasuredMb (long)?, Error (1000)?, TaskArn (300)? }`.
    - Enums are stored as strings.
    - Filtered unique index on `TenantId` where `Status IN (Queued, Waiting, Starting, Running, Stopping)`.
  - `ClientDeletion.CompletedAt : DateTimeOffset?`, `RowsTotal : long`, `RowsDeleted : long`. The migration sets `CompletedAt = DeletedAt` on existing rows.
  - DbSets `LegacyBackups`, `LegacyImportJobs`.
  - Compressed tables: `CmmsDbContext.CompressedTables` = the table names (rebuilt `WITH (DATA_COMPRESSION = PAGE)`, indexes included): `WorkOrders`, `AuditEntries`, `WorkOrderStatusChanges`, `WorkOrderTasks`, `WorkOrderLabor`, `WorkOrderAssets`, `WorkRequests`, `StockTransactions`.

- [ ] **Step 1: Write the failing tests:**
  - `Writable_leaves_out_organizations_being_set_up`.
  - `Only_one_open_legacy_job_per_client`: a second open job for the same tenant fails on save.
  - `Big_tables_are_page_compressed`: every row of `sys.partitions` for `CompressedTables` has `data_compression_desc = 'PAGE'`. This test is the guard against later migrations that rebuild these tables.
  - `Organization_tables_include_the_new_tables`: `OrganizationTables.Discover` contains `LegacyBackup` and `LegacyImportJob`, so export and deletion cover them.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Add the fields and entities, then run `cmx-ef ClientDataImport`.**
- [ ] **Step 4: Add the compression to the migration.** In the same migration, add `ALTER TABLE [t] REBUILD WITH (DATA_COMPRESSION = PAGE)` and `ALTER INDEX ALL ON [t] REBUILD WITH (DATA_COMPRESSION = PAGE)` for each compressed table, run only when `ActiveProvider` is SQL Server. `Down` rebuilds them with `NONE`.
- [ ] **Step 5: Run the tests, then the console and subscription suites** (`ConsoleModelTests`, `SubscriptionRulesTests`). Expected: PASS.
- [ ] **Step 6: Commit** `feat(0.29.7): setup stage, 4CSQL backups and jobs, background deletion fields, page compression`.

### Task 4: The setup stage and Go live

**Files:**
- Modify: `Api/Features/Subscriptions/SubscriptionGate.cs`, `Api/Features/AuthEndpoints.cs` (`/auth/me` subscription gets `setup`), `Api/Features/PmGenerator.cs`, `Api/Features/Console/ConsoleClientEndpoints.cs` (list rows get `setup`; the page gets `setupSince`, `wentLiveAt`), `Localization/ar.json`
- Create: the Go live endpoint in `Api/Features/Migration/LegacyImportEndpoints.cs`
- Test: `server/FourC.Cmms.Tests/SetupStageTests.cs`

**Interfaces:**
- Produces:
  - `SubscriptionGate.SetupRefusal` (exact copy above) and `SetupCode = "organization-setup"`. During setup a change is refused with 423 on the same allowed paths as read-only, with the header `X-Subscription: setup`.
  - `PmGenerator.LeaveOneDueAsync(CmmsDbContext db, DateOnly today, CancellationToken ct) → Task<IReadOnlyList<(Guid ScheduleId, string Code, int Skipped)>>`. It is `SkipMissedAsync`'s set and stepping, but it stops at the last occurrence on or before `today`.
  - `POST /api/operator/clients/{id}/data-import/go-live` (Owner). It:
    - refuses `NotInSetup`, and `WaitForImport` when an open `LegacyImportJob` exists;
    - sets `WentLiveAt = now` and `SetupSince = null`, then calls `LeaveOneDueAsync`;
    - writes the client's activity line (`WentLive`) and the operator log line (`WentLive`);
    - calls `SubscriptionGate.Invalidate`.

- [ ] **Step 1: Write the failing tests:**
  - `A_person_cannot_change_anything_during_setup`: a work order create gets 423 with code `organization-setup`; GET still works; `/api/auth/...` still works.
  - `The_clients_own_import_is_refused_during_setup`: `POST /api/import/check` gets 423.
  - `Automatic_jobs_skip_organizations_being_set_up`: `PmSchedulerService.RunOnceAsync` makes no work order for a due schedule while `SetupSince` is set.
  - `Me_reports_setup`: `/api/auth/me` has `subscription.setup == true`.
  - `Go_live_leaves_one_occurrence_due`: a weekly schedule due `today-20` moves to `today-6`, `Skipped == 2`, and the next scheduler run makes exactly one work order.
  - `Go_live_refused_while_an_import_waits` (`WaitForImport`); `Go_live_refused_when_not_in_setup` (`NotInSetup`); `Support_cannot_go_live` (403).
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement the setup stage.** `Standing` gains `InSetup`. `LeaveOneDueAsync` steps with the same code as `SkipMissedAsync`, refactored to share one stepping helper; `SkipMissedAsync`'s tests stay green. Add the Arabic entry.
- [ ] **Step 4: Run `SetupStageTests`, `SubscriptionGateTests` and `PmGeneratorTests`** (or their existing names). Expected: PASS.
- [ ] **Step 5: Commit** `feat(0.29.7): setup stage refuses changes and pauses automatic jobs; Go live`.

### Task 5: Deleting a client in background batches

**Files:**
- Modify: `Api/Features/OrganizationEraser.cs`, `Api/Features/Console/ConsoleClientEndpoints.cs` (`DeleteClientAsync`, `DeletionsAsync`), `Api/Program.cs` (register the worker)
- Create: `Api/Features/ClientDeletionWorker.cs`
- Test: the existing client deletion tests, updated, plus `ClientDeletionWorkerTests`

**Interfaces:**
- Produces:
  - `OrganizationEraser.EraseInBatchesAsync(CmmsDbContext db, Guid tenantId, int batchSize, Func<long, Task> deleted, CancellationToken ct) → Task`. It deletes in `Discover` order, `batchSize` rows per statement, each statement in its own transaction. A self-referencing table first has its self links set to null in batches. The organization's row goes last. It is safe to call again after an interruption.
  - `ClientDeletionWorker : BackgroundService` with `RunOnceAsync(CancellationToken ct)`. For each `ClientDeletion` whose `CompletedAt == null` it:
    1. erases in batches (2,000 rows), updating `RowsDeleted`;
    2. deletes the files (`StorageKeysAsync` is captured on the record when the delete starts) and the client's backup through `IBackupStore`;
    3. sets `CompletedAt` and writes the operator log line `ClientDeleted`.
  - `DeleteClientAsync` keeps every check and the claim. In one transaction it saves the `ClientDeletion` (`CompletedAt` null, `RowsTotal` from `CountsAsync`) and the operator log line `ClientDeletionStarted`. It answers **202** `{ deletionId }`.
  - `DeletionsAsync` rows gain `completedAt`, `rowsTotal` and `rowsDeleted`.
  - `PendingSignUps` keeps `EraseAsync`.

- [ ] **Step 1: Update the existing deletion tests** to run `ClientDeletionWorker.RunOnceAsync` after the 202, and assert the same end state as before.
- [ ] **Step 2: Write the failing tests:**
  - `Delete_answers_at_once_and_finishes_in_the_background`.
  - `An_interrupted_delete_resumes`: cancel after the first table, then `RunOnceAsync` again ends with no rows left and one `ClientDeleted` log line.
  - `Another_client_can_save_while_a_delete_runs`: with `batchSize: 10`, save a work order in another tenant between batches (from the `deleted` callback) without waiting.
  - `Trees_are_deleted_in_batches`: a location tree deeper than the batch size goes.
- [ ] **Step 3: Run them.** Expected: FAIL.
- [ ] **Step 4: Implement.** For the batches, use `RowsOf<T>(…).OrderBy(key).Take(n).ExecuteDeleteAsync`.
- [ ] **Step 5: Run the deletion suites and `ClientDeletionWorkerTests`.** Expected: PASS.
- [ ] **Step 6: Commit** `feat(0.29.7): client deletion runs in the background in small batches and resumes`.

### Task 6: Uploading a backup

**Files:**
- Create: `Api/Features/Migration/BackupStore.cs` (`IBackupStore`, `S3BackupStore`, `DiskBackupStore`)
- Modify: `LegacyImportEndpoints.cs` (from Task 4: add the upload routes), `Api/Program.cs` (registration: S3 when `Import:Bucket` is set, else disk), `Api/Infrastructure/SecurityHeaders.cs`
- Test: `server/FourC.Cmms.Tests/BackupUploadTests.cs` (the disk store end to end; S3 signing as a unit test with a fake `IAmazonS3`)

**Interfaces:**
- Produces:
  - `interface IBackupStore`:
    - `StartAsync(string key, long bytes, ct) → Task<BackupUploadStart>`;
    - `PartUrlsAsync(string key, string uploadId, IReadOnlyList<int> numbers, ct) → Task<IReadOnlyList<string>>`;
    - `CompleteAsync(string key, string uploadId, IReadOnlyList<BackupPart> parts, ct)`;
    - `AbortAsync(string key, string uploadId, ct)`;
    - `SizeAsync(string key, ct) → Task<long?>`;
    - `DownloadAsync(string key, string path, ct)`;
    - `DeleteAsync(string key, ct)`.
  - Records: `BackupUploadStart(string UploadId, long PartSize)` and `BackupPart(int Number, string ETag)`.
  - Routes under `/api/operator/clients/{id}/data-import` (Owner unless marked):
    - `POST /backup` `{ fileName, bytes }` → `{ backupId, uploadId, partSize, parts }`. It refuses `ChooseBackup` for a name not ending `.bak` or for 0 or > 15 GB. It aborts and replaces an `Uploading` backup.
    - `POST /backup/{backupId}/parts` `{ numbers }` → `{ urls }`.
    - `PUT /backup/{backupId}/parts/{n}` (disk store only; a 32 MB body limit).
    - `POST /backup/{backupId}/complete` `{ parts }`. It checks `SizeAsync == Bytes`, sets `Ready`, deletes the previous `Ready` backup's object and marks it `Removed`, and writes the operator log line `BackupUploaded`.
    - `DELETE /backup` marks the backup `Removed`, deletes the object, and writes `BackupRemoved`.
  - Keys are `{tenantId}/{backupId}.bak`. S3 part links last 1 hour.
  - `SecurityHeaders`: `connect-src 'self' https://{Import:Bucket}.s3.{Storage:Region}.amazonaws.com` when the bucket is set.

- [ ] **Step 1: Write the failing tests:**
  - `Disk_upload_round_trip`: start, 3 parts, complete → `Ready` with the bytes on disk.
  - `Upload_refuses_other_files` (`ChooseBackup` for `.zip`, 0 bytes, 15 GB + 1).
  - `A_new_upload_replaces_an_unfinished_one`: the old one is aborted, and its row is `Removed`.
  - `Complete_with_a_wrong_size_is_refused`.
  - `Support_cannot_upload` (403); `Remove_deletes_the_object`.
  - `S3_part_links_expire_in_an_hour` (a fake `IAmazonS3` records `GetPreSignedUrlRequest.Expires`).
  - `Csp_allows_the_imports_bucket_when_set`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** `S3BackupStore` uses the existing `AmazonS3Client` registration (`InitiateMultipartUpload`, `GetPreSignedURL` with `Verb = PUT` and `UploadId`/`PartNumber`, `CompleteMultipartUpload`, `AbortMultipartUpload`, `GetObjectMetadata`, `GetObject` to a file, `DeleteObject`).
- [ ] **Step 4: Run `BackupUploadTests` and `SecurityHeadersTests`.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(0.29.7): upload a 4CSQL backup straight to the imports bucket`.

### Task 7: Rules, queue, night window and the scheduler

**Files:**
- Create: `Api/Features/Migration/LegacyImportRules.cs`, `LegacyImportScheduler.cs`, `ImportMachine.cs` (`IImportMachine`, `EcsImportMachine`, `PollImportMachine`); the check, import, stop, view and report routes in `LegacyImportEndpoints.cs`
- Modify: `Api/Features/DatabaseSize.cs`, `Api/Features/EmailTemplates.cs`, `Api/Program.cs`, `Api/FourC.Cmms.Api.csproj` (add `AWSSDK.ECS`, the same 4.x line as AWSSDK.S3)
- Test: `server/FourC.Cmms.Tests/LegacyImportRulesTests.cs` (pure), `LegacyImportQueueTests.cs`

**Interfaces:**
- Produces:
  - Rules:
    - `LegacyImportRules.CanImport(LegacyImportFacts f) → string?`, with facts `record LegacyImportFacts(bool CheckPassed, bool IsActive, SubscriptionState State, DateTimeOffset? SetupSince, DateTimeOffset? WentLiveAt, bool HasWorkData, long DatabaseMb, long? MeasuredMb, long LimitMb)`.
    - The refusals, in this order: `CheckFirst`, `NotWritable` (not active, or `State >= ReadOnly`), `AlreadyLive` (`WentLiveAt != null`), `HasWorkData` (when `SetupSince == null` and work data exists), `NoRoom` (when `DatabaseMb + MeasuredMb > LimitMb`).
    - `LegacyImportRules.HasWorkDataAsync(CmmsDbContext db, ct) → Task<bool>`: any asset, location, work order, request, PM schedule, part, stock transaction, purchase order or purchase request in the organization, deleted ones included.
    - `LegacyImportRules.NextStart(DateTimeOffset now, long? measuredMb, ImportWindow w) → DateTimeOffset`, with the window as `record ImportWindow(TimeOnly Start, TimeOnly End, string TimeZone, long LargeMb)`.
  - `DatabaseSize.CurrentMbAsync(CmmsDbContext db, ct) → Task<long?>` (writes no log line).
  - Routes (Owner unless marked):
    - `GET /data-import` (any operator) → `{ setupSince, wentLiveAt, backup, lastCheck, jobs (newest 20), databaseMb, limitMb, nightStart, nightEnd, nightTimeZone, largeMb }`;
    - `POST /check`; `POST /import` (refused with `CanImport`'s message, or `AlreadyQueued`); `POST /jobs/{jobId}/stop`;
    - `GET /jobs/{jobId}` (any operator; the full report).
    - Each writes an operator log line: `LegacyCheckQueued`, `LegacyImportQueued`, `LegacyJobStopped`.
  - Queuing:
    - A check is `Queued` with no `NotBefore`.
    - An import gets `NotBefore = NextStart(now, check.MeasuredMb, window)`. Its status is `Waiting` when `NotBefore > now`, else `Queued`.
  - `IImportMachine`: `StartAsync(Guid jobId, ct) → Task<string?>` (a task ARN, or null for `Poll`) and `StopAsync(string taskArn, ct)`.
    - `EcsImportMachine` runs a `RunTask` with these settings: Fargate, `Import:Cluster`, `Import:TaskDefinition`, the subnets from `Import:Subnets` (comma-separated), `Import:SecurityGroup`, a public IP, and the container override `importer` with the command `["legacy-import","--job","<id>"]`.
  - `LegacyImportScheduler : BackgroundService` runs every minute. `RunOnceAsync(DateTimeOffset now, ct)`:
    1. Fails jobs `Starting` for more than 15 minutes (`MachineNoStart`) and `Running` with no heartbeat for 10 minutes (`MachineSilent`). It stops jobs past `MaxRunHours` with `StopAsync`, then marks them `Failed` (`TooLong`).
    2. Turns `Stopping` jobs into `Stopped`, after `StopAsync` (a `Poll` machine stops itself, step 4 of Task 8).
    3. Starts nothing if any job is `Starting`, `Running` or `Stopping`. Otherwise it takes the oldest `Queued` job, or a `Waiting` job whose `NotBefore <= now`. It sets `Starting` with a conditional update, so only one app instance wins, calls `StartAsync`, and writes the operator log line `LegacyJobStarted`.
    4. For ended jobs with `NotifiedAt == null`, writes the operator log line `LegacyJobEnded` (with the status) and queues the operator's e-mail (`EmailTemplates.LegacyJobEnded(string client, LegacyJobKind kind, LegacyJobStatus status, string? error, string link)`, through `EmailOutbox.QueuePlatformAsync`), then sets `NotifiedAt`.

- [ ] **Step 1: Write the failing pure tests** in `LegacyImportRulesTests`:
  - each refusal, in order;
  - `NoRoom` reads "This import needs about 0.5 GB; the database has 0.3 GB left under its limit." for `DatabaseMb = 8909, MeasuredMb = 512, LimitMb = 9216`;
  - `NextStart` with Cairo times. Large at 09:00 → 22:00 the same day. Large at 23:30 → now. Large at 05:59 → now. Large at 06:00 → 22:00 the same day. Small at 09:00 → now. Null measured → now.
- [ ] **Step 2: Write the failing queue tests** in `LegacyImportQueueTests`:
  - `Double_import_queues_one` (parallel posts → one job, the other `AlreadyQueued`);
  - `Large_import_waits_for_the_night`;
  - `Scheduler_starts_one_at_a_time`;
  - `Scheduler_does_not_restart_a_starting_job` (run twice → `StartAsync` called once);
  - `Silent_machine_fails`, `Slow_start_fails`, `Eight_hours_stops`;
  - `Stop_marks_stopped`;
  - `Owner_gets_an_email_when_a_job_ends`;
  - `Support_can_view_not_start`.
  Use a fake `IImportMachine`.
- [ ] **Step 3: Run them.** Expected: FAIL.
- [ ] **Step 4: Implement.**
- [ ] **Step 5: Run both classes.** Expected: PASS.
- [ ] **Step 6: Commit** `feat(0.29.7): 4CSQL check and import rules, night window and the import scheduler`.

### Task 8: The import machine

**Files:**
- Create: `Api/Features/Migration/LegacyImportCommand.cs`, `ImportMachineWork.cs`
- Modify: `Api/Program.cs` (when `args[0] == "legacy-import"`, run the command and return before the web host is built), `docker-compose.yml` (a profile `import` with an `import` service: the same build, `command: ["legacy-import","--poll"]`, `files:/data`, the same connection string; `Import__MachineSql` pointing at `sql`; the `sql` service also mounts `files:/imports:ro`)
- Test: `server/FourC.Cmms.Tests/ImportMachineTests.cs` (it restores a `.bak` made in the test from the synthetic database)

**Interfaces:**
- Consumes: `LegacyImporter` (Task 1–2), `IBackupStore` (Task 6), `LegacyImportRules` (Task 7), the job row (Task 3).
- Produces:
  - `LegacyImportCommand.RunAsync(string[] args) → Task<int>`: `--job <id>` runs one job and exits; `--poll` loops, claiming `Starting` jobs every 10 s.
  - `ImportMachineWork.RunJobAsync(IServiceProvider sp, Guid jobId, CancellationToken ct) → Task`. Its steps:
    1. Set `Running` and start the 30 s heartbeat, which writes `Stage`, `Step`, `Steps`, `Done` and `Total`.
    2. Download the backup to `Import:WorkDir`.
    3. Check the first 4 bytes are `TAPE`, else `NotABackup`.
    4. `RESTORE FILELISTONLY`, then `RESTORE DATABASE [Legacy_<job:N>] … WITH MOVE`, on `Import:MachineSql`, reading `Import:SqlWorkDir`. Any error → `RestoreFailed` with SQL Server's message.
    5. If the restored database has no `workorders` or `assets` table → `Not4Csql`.
    6. **Check:**
       1. Create `CmxCheck_<job:N>` on the machine's SQL and `MigrateAsync` it.
       2. Provision a tenant with the client's name.
       3. Measure the used pages, run the importer, and measure again; the difference is `MeasuredMb`.
       4. Save `ReportJson` and `Done`.
    7. **Import:**
       1. Check `CanImport` again against the live database. On a refusal the job is `Failed` with the message, and nothing is written.
       2. Set `SetupSince = now` if it is null. The machine can't reach the app's memory cache; the write gate's cached standing expires within 30 s, and the organization holds no work data at this point.
       3. Run the importer into the live tenant with `ActorName = "CWorks ({StartedBy})"`.
       4. Save `ReportJson` and `Done`.
    8. Between batches, a job whose row is now `Stopping` ends as `Stopped`.
    9. Always drop the restored and check databases, and delete the downloaded file.

- [ ] **Step 1: Write the failing tests** (they run `RunJobAsync` in-process with `Import:MachineSql` = the test SQL server):
  - `Check_reports_and_measures_without_touching_live`: live `AuditEntries` and work orders are unchanged, `MeasuredMb > 0`, and `ReportJson` has `Asset` 120.
  - `Import_puts_the_client_in_setup_and_imports`.
  - `Import_refused_at_start_when_the_client_was_suspended_meanwhile` (Review Focus 4).
  - `Not_a_backup` (a text file); `Not_a_4csql_database` (a `.bak` of an empty database); `Restore_error_is_reported`.
  - `Stopping_between_batches_ends_stopped`.
  - `Temporary_databases_are_dropped`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** The machine never writes warnings or record numbers to the log.
- [ ] **Step 4: Run `ImportMachineTests`.** Expected: PASS. Then `docker compose --profile import up` on the Mac and run the EGA backup through the console API by hand (Task 13 does it through the screens).
- [ ] **Step 5: Commit** `feat(0.29.7): the import machine restores a backup, checks it or imports it`.

### Task 9: Excel import from the console

**Files:**
- Create: `Api/Features/Migration/ConsoleExcelEndpoints.cs`
- Modify: `Api/Features/Import/ImportJobs.cs` (split `QueueAsync`), `Api/Features/ImportEndpoints.cs` (call the split one), `Api/Features/Import/ImportWorker.cs` (no e-mail when `UserId` is null)
- Test: `server/FourC.Cmms.Tests/ConsoleExcelImportTests.cs`

**Interfaces:**
- Produces:
  - `ImportJobs.QueueAsync(IFormFile file, CmmsDbContext db, Guid? userId, string? userName, string language, Access access, bool save, IFileStorage storage, CancellationToken ct) → Task<Guid>`. The existing overload calls it with the person's values.
  - Console routes under `/clients/{id}/data-import/excel`:
    - `GET /template` (Owner);
    - `POST /check` and `POST /run` (Owner; multipart `file`; `UserName = "CWorks ({operator})"`, `UserId = null`, `Language = "en"`, `Access(null, null)`);
    - `GET /jobs/{jobId}` and `GET /jobs/{jobId}/problems` (any operator).
  - Refused with `NotWritable` while the client is read-only or suspended. Allowed during setup.
  - Operator log lines: `ExcelCheckQueued`, `ExcelImportQueued`.

- [ ] **Step 1: Write the failing tests:**
  - `Console_excel_import_runs_for_the_client` (the worker runs it; rows land in that tenant; the job's `UserName` is "CWorks (…)");
  - `Allowed_during_setup`; `Refused_when_read_only`;
  - `The_client_sees_the_run_in_its_history` (`GET /api/import/jobs` as the client admin lists it);
  - `No_email_for_console_runs`; `Support_cannot_run`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `ConsoleExcelImportTests` and the existing import tests.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(0.29.7): Excel import from the console`.

### Task 10: What the client sees

**Files:**
- Modify: `Api/Features/ImportEndpoints.cs` (`GET /api/import/legacy`), `web/src/subscription.ts`, `web/src/components/SubscriptionBanner.tsx`, `web/src/tech/pause.ts`, `web/src/pages/settings/ImportSettings.tsx`, `web/src/locales/en.json`, `web/src/locales/ar.json`
- Test: `ImportEndpointsTests` (server), `web/src/subscription.test.ts`, `web/src/tech/pause.test.ts` (create if missing), `web/src/pages/settings/ImportSettings.test.tsx` (or the closest existing test file)

**Interfaces:**
- Produces:
  - `GET /api/import/legacy` (`SettingsManage`) → the client's 4CSQL **imports** that ended (`Done`, `Failed`, `Stopped`), newest first: `{ id, status, startedBy, startedAt, finishedAt, counts, warnings }`. Checks are never listed.
  - `Subscription` gains `setup: boolean`.
  - `subscriptionBanner` returns `subscription.setupBanner` when `setup` is true and the state isn't `ReadOnly` (read-only's banner wins).
  - `stillPaused` is true when `setup` is true.

- [ ] **Step 1: Write the failing tests:**
  - server: `Legacy_imports_listed_checks_not`;
  - web: `setup banner shows during setup`, `read-only banner wins over setup`, `the phone keeps changes waiting during setup`, `import settings lists 4CSQL imports with their report`;
  - `locales.test.ts` covers the new keys.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** Add the copy from Global Constraints; `activity.actions.ImportedFrom4CSQL` and `activity.actions.WentLive` go in both locales.
- [ ] **Step 4: Run the server class, then the web tests for `subscription`, `pause`, `ImportSettings` and `locales`.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(0.29.7): clients see the setup banner and their 4CSQL imports`.

### Task 11: The console's Data import section

**Files:**
- Create: `web/src/operator/dataImport.ts`, `web/src/operator/backupUpload.ts`, `web/src/operator/DataImport.tsx`, `web/src/operator/dataImport.test.ts`, `web/src/operator/backupUpload.test.ts`
- Modify: `web/src/operator/ClientPage.tsx` (render `<DataImport>`; a "Being set up" chip), `clients.ts` and `ClientsPage.tsx` (`setup` badge and filter), `DeletionsPage.tsx` ("Deleting… {rowsDeleted} of {rowsTotal} records" until `completedAt`), `web/src/operator/screens.test.tsx`

**Interfaces:**
- Consumes: the Task 4, 5, 6, 7 and 9 routes.
- Produces:
  - `uploadBackup(file: Blob & { name: string }, clientId: string, opts: { onProgress(p: number): void; signal?: AbortSignal; fetcher?: typeof fetch }) → Promise<void>`. It starts, asks for links in groups of 10, PUTs 3 parts at a time (credentials only for same-origin URLs), retries a part up to 3 times, reads each `ETag`, and completes.
  - `jobLine(job: LegacyJob, now: Date) → string`, `importBlocker(view: DataImportView) → string | null` (the server's copy, so the button is disabled with the reason), and `nightNote(notBefore: string, timeZone: string) → string`.

- [ ] **Step 1: Write the failing tests:**
  - `backupUpload.test.ts`: 3 parts with part 2 failing once → complete receives ETags 1–3 in order and progress ends at 1; a 4th failure rejects with the server's title; abort stops further PUTs.
  - `dataImport.test.ts`: `jobLine` for `Running` ("Importing work orders · 120,000 of 290,225 · started 22:00"), `Waiting` ("Large import: waits for the night window, starts at 22:00"), `Queued` ("Waiting for another import to finish"); each `importBlocker` reason.
  - `screens.test.tsx`: the section renders the backup line, check line, Import button, Excel buttons, history and Go live for an Owner, and none of the buttons for Support.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.**
  - The layout follows the spec's 6.1 sketch with the Control Room components.
  - The report opens in a modal: counts table, warnings (first 200, then "Download all" as a `.txt`), 4CSQL version, time and measured size.
  - Go live asks for confirmation: "4CSQL imports end for this client and PM work orders start from 4CSQL's next due dates. Go live?"
  - Polls `GET /data-import` every 5 s while a job is open.
- [ ] **Step 4: Run the operator web tests, then `cmx-web-build`.** Expected: PASS and a clean build.
- [ ] **Step 5: Commit** `feat(0.29.7): console Data import section, uploads, reports, Go live`.

### Task 12: AWS: imports bucket and the import machine

**Files:** Modify `infra/aws/cmms.yml`. Test: `server/FourC.Cmms.Tests/ImportMachineTemplateTests.cs` (read the template as `AbuseLimitTests` does), plus `cmx-lint`.

**Interfaces:**
- Produces these resources:
  - `ImportsBucket`, named `cmms-imports-${AWS::AccountId}-${AWS::Region}`:
    - AES256, public access blocked, `BucketOwnerEnforced`, no versioning, **no replication**;
    - lifecycle `ExpirationInDays: 7` and `AbortIncompleteMultipartUpload: 1`;
    - CORS: `PUT` only, from the app's address(es), all headers, `ETag` exposed.
  - `ImportsBucketPolicy`: TLS only.
  - `ImportMachineSqlSecret`: generated, 32 characters, no quotes or backslashes.
  - `ImportMachineSecurityGroup`: no ingress. `DatabaseSecurityGroup`'s inline ingress gains 1433 from it.
  - `ImportTaskRole` under `/cmms/` with the boundary: `s3:GetObject` and `s3:DeleteObject` on `ImportsBucket/*`, nothing else.
  - `TaskExecutionRole` reads `ImportMachineSqlSecret` too.
  - `ImportTaskDefinition`, family `${AWS::StackName}-import`: Fargate, Cpu 2048, Memory 8192, `EphemeralStorage.SizeInGiB 60`, volume `backup`. Two containers:
    - `sql`: a pinned `mcr.microsoft.com/mssql/server:2022-CUxx-ubuntu-22.04` (not `latest`), `ACCEPT_EULA=Y`, `MSSQL_PID=Express`, `MSSQL_MEMORY_LIMIT_MB=3072`, the secret as `MSSQL_SA_PASSWORD`, `backup` at `/backup`, a `sqlcmd` health check, not essential.
    - `importer`: `ImageUri`, essential, `DependsOn sql HEALTHY`. The same database environment and secrets as the app; `Import__MachineSql=Server=localhost,1433;User Id=sa;TrustServerCertificate=True`, with the password as `Import__MachineSqlPassword` from the secret; `Import__Bucket`, `Import__WorkDir=/backup`, `Import__SqlWorkDir=/backup`, `Storage__Region`, JSON logs to `LogGroup` with the prefix `import`.
  - The app's `TaskRole` gains:
    - `s3:PutObject`, `s3:GetObject`, `s3:DeleteObject`, `s3:AbortMultipartUpload` and `s3:ListMultipartUploadParts` on `ImportsBucket/*`;
    - `ecs:RunTask` on the import task definition family, with the condition `ecs:cluster` = the cluster;
    - `ecs:StopTask` and `ecs:DescribeTasks` on the cluster's tasks;
    - `iam:PassRole` on `TaskExecutionRole` and `ImportTaskRole`, with the condition `iam:PassedToService` = `ecs-tasks.amazonaws.com`.
  - The app's environment: `Import__Runner=Ecs`, `Import__Bucket`, `Import__Cluster`, `Import__TaskDefinition`, `Import__Subnets`, `Import__SecurityGroup`.
  - Output `ImportsBucketName`.

- [ ] **Step 1: Write the failing template tests:**
  - `Imports_bucket_is_not_replicated_and_empties_itself`;
  - `Import_machine_runs_express_at_a_pinned_version`;
  - `Import_task_role_only_reads_and_deletes_backups`;
  - `Import_machine_takes_no_connections`;
  - `App_can_start_only_the_import_task`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Edit the template.**
- [ ] **Step 4: Run the template tests and `cmx-lint`.** Expected: PASS, `CFN-LINT-OK`, and the boundary check clean. Check that `deploy-aws.yml` needs no new parameter (`ImageUri` is reused); if it does, add it.
- [ ] **Step 5: Commit** `feat(0.29.7): imports bucket and the import machine in the AWS template`.

### Task 13: Docs, release notes and acceptance on the Mac

**Files:** Modify `docs/LEGACY_MIGRATION.md`, `docs/CLIENT_CONSOLE.md`, `docs/DEPLOY_AWS.md`, `docs/SECURITY_AND_BACKUPS.md`, and `CHANGELOG.md` (`## [0.29.7] - <release date>`).

- [ ] **Step 1: Run the acceptance on the Mac** with `docker compose --profile import up`, a compose override with `Command Timeout=3600`, and `SQL_MEMORY_MB` kept at 3072. Through the console screens:
  1. EGA: upload, check, import (small, at once), the client signs in during setup and sees the banner, Go live.
  2. KandilGlass: the same into a trial, then delete it. Watch "Deleting…" finish.
  3. MEG: check, and record `MeasuredMb` (the compressed size; compare with 1.1 GB). Import with the night window moved to now through the settings. Record the run time.
  4. While MEG imports, save work orders in another organization from a script every 2 s, and record the longest wait (it should stay under 1 s).
  Write all figures in the decisions file and in `LEGACY_MIGRATION.md`'s results.
- [ ] **Step 2: Write the docs.**
  - `LEGACY_MIGRATION.md`:
    - the console path first, the command line second;
    - the setup stage and Go live;
    - re-runs finishing the job (remove "delete and start again");
    - records deleted in 4CSQL between backups stay;
    - the new sizes and times;
    - attachments not in the backup (60,740 of 60,741 MEG links are `C:\` paths).
  - `CLIENT_CONSOLE.md`: Data import, Go live, background deletion (replace "one transaction"), Support's view.
  - `DEPLOY_AWS.md`: the imports bucket, the import machine, the cost (about $0.13 an hour of a run), and the AWS acceptance checklist from spec section 7 (EGA by day; MEG at night; database size before and after).
  - `SECURITY_AND_BACKUPS.md`: page compression, `Import:DatabaseLimitMb` next to the 10 GB cap and the 7 GB alarm.
  - CHANGELOG entry.
- [ ] **Step 3: Run the full gate** (`gate.sh`). Expected: every section passes; read `gate.log`.
- [ ] **Step 4: Commit** `docs(0.29.7): client data import guide, console, AWS and backups docs; release notes`.
- [ ] **Step 5: Stop for the owner.** Report the figures and the gate result. Merge, push or release only on the owner's word: `scripts/release.sh 0.29.7` with `RELEASE_DRIVE_DIR="…/1000 CMX/00 Development"`, and GitHub Desktop closed while it runs.
