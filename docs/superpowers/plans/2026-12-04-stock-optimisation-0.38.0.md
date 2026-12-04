# CMX 0.38.0 Stock-Level Optimisation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every store level of a stocked part gets a recommended minimum, re-order level, maximum and re-order quantity that traces to its demand, lead time and service level; a batch of recommendations becomes a stock level change that someone else approves, and approving it changes the levels the re-order proposal uses.

**Architecture:**
- **Pure arithmetic** lives in `server/FourC.Cmms.Core/Inventory/StockMath.cs`: z table, Φ, safety stock, re-order point, order quantity, pack rounding, insurance levels, kinds, expected stock-outs and average value.
- **`StockOptimisationService`** gathers the facts for an organization with set-based queries in a full-organization context and writes one `StockRecommendation` per store level. It is called by the daily job and "Recalculate now". It never writes `StockLevel`.
- **`StockLevelChange`** is the only path that writes recommended numbers to `StockLevel`: proposed, then approved (applied), rejected or withdrawn.
- **Folders.** New server code goes in `server/FourC.Cmms.Api/Features/StockOptimisation/` (namespace `FourC.Cmms.Api.Features.StockOptimisation`). Entities go in `server/FourC.Cmms.Core/Inventory/StockOptimisation.cs`.

**Tech Stack:**
- ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server.
- xUnit + `SkippableFact` + `ApiFixture` (see `AbcTests.cs`, `AssetHealthServiceTests.cs`).
- React 19 + Mantine 8 (+ @mantine/charts) + react-query + Vitest (no DOM: `renderHtml`).

**Spec:** `docs/superpowers/specs/2026-12-04-stock-optimisation-0.38.0-design.md`, decided under the owner's go-ahead of 4 Dec 2026.
- "§N" means the spec's section "The design" §N; "Exact values" means that section. Read the spec before any task.
- Plan against main 383dbe5 (v0.37.0 plus its due-time fix).

**Build method:** subagent-driven, then release on green (the owner's go-ahead).

## Global Constraints

- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/stock-optimisation-0.38.0`, branch `feature/stock-optimisation-0.38.0`.
  - Helpers `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`.
- **Commands:**
  - Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>" -- xUnit.MaxParallelThreads=2`.
  - Migration: `WT=$WT $H/cmx-ef <Name>`.
  - Web tests: `WT=$WT $H/cmx-web <filter>`.
  - Exit code 235 means the SQL container ran out of memory: `docker start cmmsx-sql-1`, then re-run.
- **How tests run:** never run `npm` or `dotnet` on the Mac. Run one SQL-backed command at a time. Implementers run only filtered tests; the full gate is the controller's.
- **Commits:**
  - Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - Commit only your own files. Never stash, reset or switch branches.
  - Never print passwords, keys or tokens. Keep the owner's e-mail out of code and docs.
  - Do not dispatch subagents.
- **Words:** every user-visible text has Arabic, in server `server/FourC.Cmms.Api/Localization/ar.json` and web `web/src/locales/ar.json`. No key may be repeated in an object. Plain words: no "SKU", "EOQ" or "σ" in screens or the guide except in the formula table.
- **Whole-model guards:** every new table and column passes:
  - GuardFilterLiftTests;
  - AuditScopeTests;
  - NameColumnTests;
  - ClientDeletionTests and OrganizationExportTests;
  - SiteFilterSqlTests and FilterLeakTests;
  - ArabicCoverageTests and LocalizationFileTests;
  - the permission and role tests (a new permission code).
- **Exact values (spec "Exact values"):**
  - Service levels: Critical 99, High 97.5, Medium 95, Low 90.
    - Choices are 90, 95, 97.5, 98, 99 and 99.5.
    - z = 1.2816, 1.6449, 1.9600, 2.0537, 2.3263, 2.5758.
  - Φ through erf (Abramowitz & Stegun 7.1.26), 4 places. Pins:
    - Φ(0) = 0.5000;
    - Φ(1.6449) = 0.9500;
    - Φ(2.3263) = 0.9900;
    - Φ(−1) = 0.1587.
  - Settings defaults and ranges:
    - HistoryMonths 12 (6–36);
    - DefaultLeadTimeDays 30 (1–365);
    - OrderCoverDays 90 (7–365);
    - OrderingCost null (≥ 0 when set);
    - HoldingRatePercent 20 (1–100);
    - SlowMovingDays 180 (30–730, at most HistoryMonths × 30);
    - ObsoleteDays 730 (greater than SlowMovingDays, up to 1,825);
    - CriticalSpareMinimum 1 (1–100);
    - UnlinkedClass Medium;
    - NeedsApproval true.
  - Fixed: MinHistoryMonths 3; LeadTimeSamplesNeeded 3; lead-time samples 0–365 days over the last 24 months; σd = σm ÷ √30.4375.
  - Rounding: quantities round up to whole units (`Math.Ceiling`); money 2 places; stock-outs 1 place.
  - Insurance levels: Minimum n, re-order level n − 1, re-order quantity 1, maximum n.
- **Organization time:** "today" and the window months are the organization's local dates (`OrganizationTime.Today(now, zone)`), never the UTC date.
- **Limits:**
  - list `pageSize` ≤ 100;
  - Excel and reports ≤ 5,000 rows;
  - a change ≤ 5,000 lines;
  - lead-time samples shown ≤ 24.
- **Permissions:**
  - View: `inventory.view`. This covers money too, because stock value is already visible there.
  - Propose and recalculate: `inventory.manage`.
  - Approve and reject: the new `inventory.approveLevels`.
  - Settings: `settings.manage`.
  - Move and write off use the existing `inventory.transact` dialogs.
- **Data scope:**
  - Readers see only stores on the person's sites (the existing inventory site rule; find it in `InventoryEndpoints`).
  - Only `StockOptimisationService` uses a full-organization `FixedTenantContext`. No new `AllSites()`/`IgnoreQueryFilters()` statement unless it is allowlisted with a reason.
- **The proposal is unchanged:** no edit to `GET /api/inventory/proposal` or `SuggestedQuantity`.

## Review Focus

1. **Critical spares are never recommended to zero.**
   - A covered level of a critical spare (flag alone, or a protected asset on that site) with no use, too little history or no movement gets insurance levels.
   - It is never on the slow list (Tasks 3, 4).
2. **Feeder stores and kit components are not obsolete.**
   - A store whose stock leaves only by TransferOut, or only through kit assembly (KitOut), has use and gets a Regular recommendation (Task 3).
3. **Recently stocked parts are left alone.**
   - A level first received 100 days ago and never used is Kind New, with no numbers.
   - A level that never moved is New (Tasks 2, 3).
4. **An approved change never overwrites an edit.**
   - A level edited between proposing and approving is SkippedChanged, and the others still apply.
   - The proposer cannot approve; a one-store-site approver cannot approve a change with another site's line (Task 5).
5. **A site-limited storekeeper** sees only their stores in the list, totals, slow list, critical spares, Excel, both reports and changes (Tasks 4, 5, 6).

---

### Task 1: Model, settings, permission, migration and the R28 fix

**Files:**
- Create: `server/FourC.Cmms.Core/Inventory/StockOptimisation.cs`.
- Modify:
  - `Core/Tenancy/Tenant.cs` (`StockSettings`, `TenantSettings.Stock`);
  - `Core/Identity/Identity.cs` (`InventoryApproveLevels`, with English and Arabic description);
  - `Core/Services/TenantProvisioning.cs` (Maintenance Manager keeps "all except users/settings manage", so it gains the permission with no edit; check and pin with a test);
  - `Core/Ai/Ai.cs` (`AiFeature.StockLevels` appended; `AiCall.PartId`);
  - `Core/Data/CmmsDbContext.cs` (sets, configuration);
  - `Core/Auditing/AuditScope.cs` (`Excluded` adds `StockRecommendation`);
  - the organization export list (recommendations excluded, changes and lines included);
  - `Features/AdminEndpoints.cs` (the general `PUT /settings` keeps `Stock` like `Health`);
  - `Core/Assets/HealthMath.cs` (`EndOfLife` returns null when `expectedLife <= 0`);
  - the data-quality "no expected life" queue (treat ≤ 0 as missing).
- Migration: `WT=$WT $H/cmx-ef StockOptimisation0380`. It also appends `inventory.approveLevels` to roles named Administrator and Maintenance Manager with the `JSON_MODIFY … NOT EXISTS` pattern of `20261123060348_PurchaseRequests.cs:421`.
- Tests: `server/FourC.Cmms.Tests/StockOptimisationModelTests.cs`; add the R28 tests to `HealthMathTests` and the quality-queue test class.

**Interfaces (produces):**
- `public enum StockKind { Regular = 1, Sporadic = 2, CriticalInsurance = 3, New = 4, NotEnoughHistory = 5, SlowMoving = 6, Obsolete = 7, NoUse = 8 }`.
- `public enum LeadTimeSource { Actual = 1, Catalogue = 2, Part = 3, Default = 4 }`.
- `public class StockRecommendation : Entity, ITenantOwned`, unique (TenantId, StockLevelId). Fields:
  - `Guid TenantId, StockLevelId, PartId, StoreId`;
  - `DateOnly CalculatedOn`; `StockKind Kind`; `Criticality Class`; `decimal ServiceLevel` (4,1);
  - `decimal DailyUse` (18,6), `decimal DailySpread` (18,6), `decimal LeadTimeDays` (9,2), `decimal LeadTimeSpread` (9,2);
  - `LeadTimeSource LeadTimeSource`, `int LeadTimeSamples`;
  - `decimal? MinLevel, ReorderLevel, MaxLevel, ReorderQuantity` (18,4);
  - `decimal ValueBefore, ValueAfter, ExcessValue` (18,2); `decimal? StockoutsBefore, StockoutsAfter` (9,1);
  - `DateOnly? LastUseOn, HistoryStart`; `bool IsCriticalSpare, IsCovered`;
  - `string Facts` (nvarchar(max) JSON);
  - `string? AiText` (nvarchar(2000)), `string? AiLanguage` (10), `DateTimeOffset? AiAt`.
- `public enum StockLevelChangeStatus { Proposed = 1, Applied = 2, Rejected = 3, Withdrawn = 4 }` and `public enum StockLevelChangeResult { Pending = 1, Applied = 2, SkippedChanged = 3, SkippedGone = 4 }`.
- `public class StockLevelChange : TenantEntity`:
  - `string Number` (20, unique per tenant), `StockLevelChangeStatus Status`;
  - `Guid ProposedById`, `string ProposedByName`, `DateTimeOffset ProposedAt`;
  - `Guid? DecidedById`, `string? DecidedByName`, `DateTimeOffset? DecidedAt`;
  - `string? Note` (500), `string? RejectReason` (500);
  - `int LineCount`;
  - `List<StockLevelChangeLine> Lines`.
- `public class StockLevelChangeLine : Entity, ITenantOwned`:
  - `Guid TenantId, ChangeId, StockLevelId, PartId, StoreId`;
  - old and new `Min, Reorder, Max, ReorderQuantity` (18,4);
  - `StockLevelChangeResult Result`;
  - `decimal ValueBefore, ValueAfter` (18,2); `decimal? StockoutsBefore, StockoutsAfter` (9,1).
- `public sealed class StockSettings` with the defaults above (`ServiceLevels` as a `Dictionary<Criticality, decimal>`) and `TenantSettings.Stock = new()`.

- [ ] **Step 1: Write the failing tests** in `StockOptimisationModelTests`:
  - `New_orgs_have_default_stock_settings`: the values above.
  - `Saving_general_settings_keeps_stock_settings`: set `Stock.HistoryMonths = 18` through `PUT /api/settings/stock`, save the general settings, and it is still 18. (Write this test after Task 4 adds the endpoint; in Task 1, set the value directly in the database.)
  - `Maintenance_manager_of_a_new_org_can_approve_levels`.
  - `HealthMathTests.End_of_life_is_null_when_expected_life_is_zero_or_less`: `EndOfLife(5m, 0m, today)` and `EndOfLife(5m, -1m, today)` → null.
  - In the quality-queue test class, `An_expected_life_of_zero_counts_as_missing`.
- [ ] **Step 2:** Run the new tests. Expected: FAIL.
- [ ] **Step 3:** Add the entities, settings, permission, AI member and configuration. Generate the migration `StockOptimisation0380` and add the role SQL. Make the R28 edits.
- [ ] **Step 4:** Run the class, the R28 tests and the guards: `FullyQualifiedName~StockOptimisationModelTests|FullyQualifiedName~HealthMathTests|FullyQualifiedName~AuditScopeTests|FullyQualifiedName~NameColumnTests|FullyQualifiedName~OrganizationExportTests|FullyQualifiedName~SiteFilterSqlTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~Permission`. Expected: PASS. Then run `ClientDeletionTests` on its own.
- [ ] **Step 5:** Commit `feat(stock): model, settings, permission and migration for stock optimisation (0.38.0)`.

### Task 2: The pure arithmetic

**Files:**
- Create: `server/FourC.Cmms.Core/Inventory/StockMath.cs`.
- Test: `server/FourC.Cmms.Tests/StockMathTests.cs` (plain `[Fact]`, no database).

**Interfaces (produces), all `public static` in `StockMath`:**
- `decimal Z(decimal serviceLevel)` from the fixed table; any other value throws `ArgumentOutOfRangeException`.
- `double Phi(double k)`, 4 places.
- `record Demand(decimal Total, int CountedMonths, int CountedDays, int MonthsWithUse, decimal Daily, decimal DailySpread)` and `Demand Rates(IReadOnlyList<(int Days, decimal Use)> countedMonths)`. Daily = Total ÷ CountedDays; σm is the population standard deviation of the monthly uses; DailySpread = σm ÷ √30.4375.
- `record LeadTime(decimal Days, decimal Spread, LeadTimeSource Source, int Samples)` and `LeadTime Lead(IReadOnlyList<int> samples, int? catalogueDays, int? partDays, int defaultDays)`.
- `record Levels(decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity)`.
- `Levels Regular(decimal daily, decimal dailySpread, LeadTime lt, decimal z, decimal unitCost, StockSettings s, decimal? packSize, int? minPacks)`, following spec §4.1.
- `Levels Insurance(int n)` gives (n, n − 1, n, 1).
- `Levels WithInsuranceFloor(Levels l, int n)`: Min ≥ n, Reorder ≥ n − 1, Max = Reorder + ReorderQuantity.
- `Levels Stop` = (0, 0, 0, 0).
- `StockKind KindOf(KindInput i)` following the spec §4 table in order, with `record KindInput(bool Covered, bool EverMoved, bool EverUsed, int CountedMonths, decimal Daily, decimal OnHand, int DaysSinceLastUseOrStart, StockSettings S)`.
- `record Outlook(decimal AverageValue, decimal? StockoutsPerYear)` and `Outlook Outlook(Levels? levels, decimal daily, LeadTime lt, decimal dailySpread, decimal onHand, decimal unitCost)`, following §6. Pass the current levels for "before" and the recommendation for "after". Levels with ReorderQuantity 0 count as not re-ordered.

- [ ] **Step 1: Write the failing tests** (exact values):
  - `Z_table`: 95 → 1.6449, 99 → 2.3263; 96 → throws.
  - `Phi_pins`: the four Φ pins.
  - `Rates_example`: 12 months of 30 days with uses [10,12,8,10,10,10,10,10,10,10,10,10] → Total 120, Daily 0.3333…, σm = √(8/12) = 0.8165, DailySpread = 0.8165 ÷ √30.4375 = 0.1480 (4 places).
  - `Lead_actual_needs_three_samples`: [10,20,30] → Days 20, Spread 8.165 (population), Actual, 3. [10,20] with catalogue 14 → Catalogue, Days 14, Spread 0.
  - `Regular_example`: daily 1, spread 0.5, lead 10 days with spread 0, z 1.6449, cost 10, OrderCoverDays 90, no pack.
    - σLT = √(10 × 0.25) = 1.5811;
    - SS = 2.6008 → Min 3;
    - ROP = 12.6008 → 13;
    - Q = 90;
    - Max 103.
  - `Regular_rounds_order_to_the_pack`: Q 90 with pack 25 and min packs 2 → 100; with pack 25 and min packs 5 → 125.
  - `Eoq_when_ordering_cost_is_set`: daily 1, S 50, H 20%, c 10 → EOQ = √(2 × 365 × 50 ÷ 2) = 135.09 → 136.
  - `Insurance_levels`: n = 1 → (1, 0, 1, 1); n = 3 → (3, 2, 3, 1).
  - `Insurance_floor`: Regular (0, 0, 2, 2) with n = 1 → (1, 0, 2, 2).
  - `Kinds`, one assertion per spec row, including:
    - covered and never moved → CriticalInsurance;
    - never moved → New;
    - never used, started 100 days ago → New;
    - started 200 days ago → SlowMoving;
    - 800 days → Obsolete;
    - d = 0, on hand 0, 200 days → NoUse;
    - d > 0 with 2 counted months → NotEnoughHistory;
    - d > 0 with use in 2 of 12 months → Sporadic.
  - `Outlook_example`: before = levels (0, 5, 0, 10), daily 1, lead 10, spread → σLT 1.5811, cost 10.
    - SS₀ = −5;
    - value = (0 + 5) × 10 = 50;
    - stock-outs = 36.5 × (1 − Φ(−3.1623)) = 36.47 → 36.5 (1 place).
    - A not re-ordered level with daily 1 and on hand 4 → 365 ÷ 4 = 91.25, capped at 12.
- [ ] **Step 2:** Run `FullyQualifiedName~StockMathTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level arithmetic (0.38.0)`.

### Task 3: Facts and the service, with the daily job

**Files:**
- Create: `Features/StockOptimisation/StockOptimisationService.cs` (follow `Features/Health/AssetHealthService.cs` 30–210: gate, waits, `FixedTenantContext`, per-organization try/catch).
- Modify: `Features/PlatformJobs.cs` (add "Calculating stock levels" after the health job); the sample-data load (`AdminEndpoints`) calls `TryRecalculateOrgAsync` like health.
- Test: `server/FourC.Cmms.Tests/StockOptimisationServiceTests.cs`.

**Interfaces:**
- Consumes `StockMath` (Task 2) and the entities (Task 1).
- Produces:
  - `static Task<StockRun> RecalculateOrgAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, CancellationToken ct, TimeSpan? wait = null)`. A busy gate throws `DomainException` 409, "Stock levels are being calculated. Try again in a minute." (with Arabic).
  - `record StockRun(int Levels, int WithNumbers, IReadOnlyDictionary<StockKind,int> ByKind, double Seconds)`.
  - `TryRecalculateOrgAsync(...)` → `StockRun?`; it logs and swallows a 409 or any failure.
  - `RunDailyAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)` covers every writable organization, skips one already calculated on its local today, and logs one success line with organizations, levels and seconds.
  - `internal static` fact loaders that the readers and tests use:
    - monthly use per level;
    - first movement and last use per level;
    - lead-time samples per part;
    - class and covered sites per part.

  Each is one grouped query per organization (no per-level queries).

- [ ] **Step 1: Write the failing tests** (two-site organization seeded through the ledger API or `StockLedger.PostAsync`; dates relative to a fixed `now` in Africa/Cairo):
  - `Regular_level_traces_to_its_ledger`: 12 months of issues and 3 PO deliveries. The stored row equals `StockMath` on those facts: Kind, the four numbers, Actual lead time, 3 samples.
  - `Returns_reduce_use_and_receipts_adjustments_and_transfers_in_do_not_count`.
  - `Feeder_store_with_only_transfers_out_is_regular` (Review Focus 2).
  - `Kit_component_used_only_by_kit_assembly_is_regular` (Review Focus 2).
  - `Window_is_whole_months_before_the_current_month`: an issue on today's date and one 13 months ago don't count; an issue at 23:30 on the last day of last month, Cairo time, counts.
  - `Critical_flag_alone_covers_every_site_with_a_level_and_gets_insurance` (Review Focus 1).
  - `Critical_by_asset_covers_only_that_assets_site`: the other site's level with no use is SlowMoving.
  - `New_and_never_moved_levels_get_no_numbers` (Review Focus 3).
  - `Serial_kits_and_inactive_parts_get_no_row`.
  - `Recalculate_removes_rows_of_deleted_levels_and_clears_ai_text_when_numbers_change`.
  - `Daily_run_skips_an_org_already_calculated_today_and_uses_the_local_day`.
  - `Busy_recalculate_answers_409`.
- [ ] **Step 2:** Run `FullyQualifiedName~StockOptimisationServiceTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level recommendations service and daily job (0.38.0)`.

### Task 4: Read endpoints, recalculate and settings endpoints

**Files:**
- Create:
  - `Features/StockOptimisation/StockOptimisationReadEndpoints.cs`;
  - `Features/StockOptimisation/StockSettingsEndpoints.cs` (copy `Features/Health/HealthSettingsEndpoints.cs`: `SettingsDiff` and `AuditLog.Event`; no recalculation in the request).
- Modify: endpoint registration.
- Test: `server/FourC.Cmms.Tests/StockOptimisationReadTests.cs`.

**Interfaces (produces):** the routes and payloads in spec §9 and §12.
- `GET /api/stock-optimisation?siteId&storeId&class&kind&criticalSpare&search&changesOnly&sort=excess|stockouts|part&page&pageSize` → `{ total, totals: { valueBefore, valueAfter, stockoutsBefore, stockoutsAfter, excess, byKind }, rows: [...] }`. Each row has the current four, the recommended four, kind, class, service level, daily use × 30.4375 as "a month", lead time and source, value and stock-outs before/after, excess, and the flags.
- `GET /api/stock-optimisation/{stockLevelId}` → the row plus `months: [{ month, use }]`, `leadSamples: int[] (≤ 24)` and `why: [{ key, values }]`. The keys are translated on the web.
- `GET /api/stock-optimisation/slow`, `GET /api/stock-optimisation/critical-spares` and `GET /api/stock-optimisation.xlsx`, following spec §5 and §9 (≤ 5,000 rows, `ListExport.TruncatedHeader`).
- `POST /api/stock-optimisation/recalculate`: `inventory.manage`; 0 s wait; 409 when busy; returns `StockRun`.
- `GET`/`PUT /api/settings/stock` (`settings.manage`). Validation messages per field, with Arabic. The PUT does not recalculate.

- [ ] **Step 1: Write the failing tests:**
  - `List_totals_cover_the_whole_filter_not_the_page`.
  - `Site_limited_storekeeper_sees_only_their_stores`, across the list, totals, slow list, critical spares and Excel (Review Focus 5).
  - `Critical_spares_rows_per_covered_site_with_status`: OK, Below minimum and None held, a serial part counted in units, and a flag-only part.
  - `Slow_list_leaves_out_covered_levels_and_serial_parts` (Review Focus 1).
  - `Detail_trace_has_months_samples_and_why`.
  - `Settings_validation`: SlowMovingDays 400 with HistoryMonths 12 → 400 "Must be at most 360 days (the history length)." Obsolete ≤ slow, and a service level outside the choices, are refused too.
  - `Settings_save_does_not_recalculate`.
  - `Excel_is_capped_at_5000_with_the_truncation_header` (use a test hook like `RiskMost` in 0.37.0, as an `internal` parameter rather than a mutable static).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus `FilterLeakTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level recommendation endpoints and settings (0.38.0)`.

### Task 5: Stock level changes and approvals

**Files:**
- Create: `Features/StockOptimisation/StockLevelChangeEndpoints.cs`.
- Modify: `Features/MyApprovalsEndpoints.cs` (list and count Proposed changes for approvers, not their own).
- Test: `server/FourC.Cmms.Tests/StockLevelChangeTests.cs`.

**Interfaces (produces):**
- `POST /api/stock-level-changes`, with body `{ recommendationIds?: Guid[], filter?: <the list filter>, note?: string }`. Needs `inventory.manage`.
  - It returns the change, or with `NeedsApproval` off, the applied change.
  - It is refused with 400 when no line is left, or when there are more than 5,000 lines.
  - It is refused with 409 "Already in change SLC-000012." when a level is in another Proposed change.
  - New and NotEnoughHistory rows, and lines equal to the current levels, are dropped.
- `GET /api/stock-level-changes?status&page` and `GET /api/stock-level-changes/{id}`, with the lines paged by 100.
- `POST /api/stock-level-changes/{id}/approve`, `…/reject` (`{ reason }`, required, ≤ 500) and `…/withdraw`.
- Numbers are `SLC-000001`, per organization. Use the existing numbering service if it supports a new series; otherwise use a max+1 inside the save transaction with the unique index as a guard.
- **Apply:** in one transaction, load the tracked `StockLevel`s and set the four only where all four equal the old values. Each line gets Applied, SkippedChanged or SkippedGone. Write one `AuditLog.Event`.

- [ ] **Step 1: Write the failing tests:**
  - `Propose_then_approve_changes_the_levels_the_proposal_uses`: after approval, `GET /api/inventory/proposal` lists the level at the new re-order level.
  - `Proposer_cannot_approve_their_own_change`: 400, "You can't approve your own change." (with Arabic).
  - `Edited_level_is_skipped_others_apply` (Review Focus 4).
  - `Approver_limited_to_one_site_cannot_approve_another_sites_line`: 403.
  - `Needs_approval_off_applies_at_once`.
  - `Level_in_another_proposed_change_is_refused`.
  - `Reject_needs_a_reason_and_withdraw_is_only_for_the_proposer`.
  - `My_approvals_lists_proposed_changes_for_approvers_but_not_the_proposer`.
  - `Approval_is_audited_as_part_edits_by_the_approver_with_one_summary_event`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus `MyApprovals` tests. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level changes with approval (0.38.0)`.

### Task 6: Reports

**Files:**
- Create: `Features/StockOptimisation/StockOptimisationReports.cs`.
- Modify: `Features/ReportEndpoints.cs` `Catalog` (two `ReportDef`s) and `Features/Dashboards/ReportRunner.cs` (two cases).
- Test: `server/FourC.Cmms.Tests/StockOptimisationReportTests.cs`; add both keys to `ReportArabicTests` without exempting bilingual columns.

**Interfaces (produces):** `stock-recommendations` and `critical-spares`, following spec §11.
- Bilingual: part and store names go through `Bilingual.Arabic`, labels through `Translator.T`.
- Capped at 5,000 rows with "the first 5,000"; the summary counts all rows.

- [ ] **Step 1: Write the failing tests:**
  - `Recommendations_report_rows_equal_the_list`: same rows and order for the same filter.
  - `Critical_spares_report_equals_the_endpoint`.
  - `Reports_respect_site_limits`.
  - `Cap_and_notice` (internal parameter).
  - The Arabic report test covers both keys.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus `ReportArabicTests` and `ReportCatalog`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock recommendations and critical spares reports (0.38.0)`.

### Task 7: AI explanation

**Files:**
- Create: `Features/Ai/AiStockLevels.cs` (follow `AiDiagnose.cs` and `AiReport.cs`: JSON schema, `AiService.RunAsync`).
- Modify: `AiService` if `RunAsync` needs the part link (`AiCall.PartId`).
- Test: `server/FourC.Cmms.Tests/AiStockLevelsTests.cs` (the fake AI client used by the existing AI tests).

**Interfaces (produces):**
- `POST /api/stock-optimisation/{stockLevelId}/explain` → `{ text, cached }`.
  - Needs `inventory.view` and the organization's AI on; otherwise 403 with the existing "AI is off" message.
  - Answers 400 for New and NotEnoughHistory.
- The prompt carries only this row's numbers, the why lines and the language, and asks for at most 3 sentences with no new numbers.
- The answer is stored in `AiText`/`AiLanguage`/`AiAt`. A repeat request in the same language returns `cached: true` without a call. Another language makes a new call.

- [ ] **Step 1: Write the failing tests:**
  - `Explain_calls_ai_once_and_caches`.
  - `Explain_in_arabic_asks_in_arabic`.
  - `Explain_refused_when_ai_off_or_no_numbers`.
  - `Explain_counts_against_the_allowance_and_logs_part_id`.
  - `Over_limit_uses_the_existing_message`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus the existing AI test classes. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): AI explanation of a stock level recommendation (0.38.0)`.

### Task 8: Web — Recommendations

**Files:**
- Create:
  - `web/src/pages/inventory/StockLevelsTab.tsx`;
  - `web/src/pages/inventory/StockRecommendations.tsx` (filters, cards, table, drawer);
  - `web/src/pages/inventory/stockLevels.ts` (pure helpers);
  - tests `stockLevels.test.ts` and `StockRecommendations.test.tsx`.
- Modify: `web/src/pages/inventory/InventoryPage.tsx` (the "Stock levels" tab, `inventory.view`); `web/src/locales/en.json` and `ar.json`.

**Interfaces (produces):**
- `stockLevels.ts`:
  - `whyLines(why, t) → string[]`;
  - `kindLabel(kind, t)`;
  - `changeLabel(current, recommended) → 'up'|'down'|'same'|'stop'`;
  - `cardFigures(totals)`;
  - `monthBars(months)`, which returns no bars when every month is 0.
- Sub-tabs: Recommendations (this task); Slow and obsolete, Critical spares and Changes (Task 9).

- [ ] **Step 1: Write the failing tests:**
  - helpers: `changeLabel` cases; `whyLines` renders an Actual lead time with its sample count, a Planned one with its source, and the insurance reason;
  - render: the cards show now → recommended; the propose buttons are hidden without `inventory.manage`; Explain is hidden when AI is off; New and NotEnoughHistory rows show "Too soon to recommend" with no numbers.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web stockLevels`. Expected: FAIL.
- [ ] **Step 3:** Implement. Tables scroll on a phone (`ScrollArea`), as in 0.37.0. Arabic everywhere.
- [ ] **Step 4:** Run the web tests for the folder. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level recommendations screen (0.38.0)`.

### Task 9: Web — Slow and obsolete, Critical spares, Changes, Settings, My approvals

**Files:**
- Create:
  - `web/src/pages/inventory/SlowStock.tsx`;
  - `CriticalSpares.tsx`;
  - `StockLevelChanges.tsx` (list and detail);
  - `web/src/pages/settings/StockSettingsPage.tsx`, `stockSettings.ts` (copy `HealthSettingsPage.tsx`, `healthSettings.ts`: validate, `canSave`, seed once);
  - tests for each.
- Modify:
  - `web/src/pages/approvals/MyApprovalsPage.tsx`;
  - the settings menu;
  - `TransfersTab`/adjustment dialog openers, if a prefill prop is needed;
  - locales.

- [ ] **Step 1: Write the failing tests:**
  - settings `validate`: slow ≤ history × 30, obsolete > slow, service-level choices;
  - `canSave`;
  - the Changes detail shows Applied / Skipped (changed since) per line;
  - approve and reject are hidden for the proposer and for people without `inventory.approveLevels`;
  - My approvals shows stock level changes with their count;
  - the slow list hides Move and Write off without `inventory.transact`;
  - the critical-spares status badges.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the web tests for the touched folders, plus `placeScreens`, `menuModules` and the locale tests. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): slow stock, critical spares, changes and stock settings screens (0.38.0)`.

### Task 10: Docs and changelog

**Files:**
- Create: `docs/STOCK_OPTIMISATION.md` (the guide: what each number means, the formula table, kinds, critical spares, approval, settings, limits, "what it does not do").
- Modify:
  - `CHANGELOG.md` (`## [0.38.0] - <date>`, plain words, including the R28 fix and the migration name);
  - `docs/API.md` (the new routes);
  - `docs/AI_ASSISTANT.md` (the new use);
  - `docs/ASSET_HEALTH.md` (expected life 0 now counts as missing).

- [ ] **Step 1:** Write the docs.
- [ ] **Step 2:** Run the doc and locale tests (`FullyQualifiedName~Docs|FullyQualifiedName~Localization`). Expected: PASS.
- [ ] **Step 3:** Commit `docs(stock): guide, changelog and API for stock optimisation (0.38.0)`.
