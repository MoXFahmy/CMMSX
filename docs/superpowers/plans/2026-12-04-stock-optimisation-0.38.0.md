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
  - `Core/Identity/Identity.cs` (`InventoryApproveLevels`). Give it an English name only: `new(InventoryApproveLevels, "Inventory", "Approve stock level changes")`. `PermissionInfo(Code, Group, Name)` has no Arabic field, and no permission name is translated today; that is an existing gap, not part of this release (pre-flight M1).
  - `Core/Services/TenantProvisioning.cs` (Maintenance Manager keeps "all except users/settings manage", so it gains the permission with no edit; check and pin with a test);
  - `Core/Ai/Ai.cs` (`AiFeature.StockLevels` appended; `AiCall.PartId`);
  - `Core/Data/CmmsDbContext.cs`: the sets and configuration, plus the site query filters (pre-flight F6) and the foreign keys (pre-flight F8). Both are listed under Interfaces.
  - `Core/Auditing/AuditScope.cs`: `Excluded` adds `StockRecommendation` and `StockLevelChangeLine`. `StockLevelChange` is a `TenantEntity`, so it stays recorded; `AuditScopeTests` asserts that (pre-flight F5).
  - `Core/People/NameColumns.cs` (the two name columns of `StockLevelChange`) (pre-flight F7);
  - `Features/ActivityEndpoints.cs` (`ActivitySites.Own` adds `"StockLevelChange"`) (pre-flight F6);
  - the organization export list (recommendations excluded, changes and lines included);
  - `Features/AdminEndpoints.cs` (the general `PUT /settings` keeps `Stock` like `Health`, ~380);
  - `Core/Assets/HealthMath.cs` (`EndOfLife` returns null when `expectedLife <= 0`);
  - the data-quality "no expected life" queue: **no edit**. `AssetHealthReadEndpoints.cs:340–341` already counts a life of 0 or less (the asset's own, else its category's) as missing. Add a regression pin only (pre-flight F9).
- Migration: `WT=$WT $H/cmx-ef StockOptimisation0380`. It also appends `inventory.approveLevels` to roles named Administrator and Maintenance Manager with the `JSON_MODIFY … NOT EXISTS` pattern of `20261123060348_PurchaseRequests.cs:421`.
- Tests: `server/FourC.Cmms.Tests/StockOptimisationModelTests.cs`; add the R28 tests to `HealthMathTests` and `AssetHealthReadTests` (pre-flight F9).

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
  - `MinHistoryMonths` and `LeadTimeSamplesNeeded` are `public const int … = 3`. They are fixed, so they are not saved settings and the settings endpoint can't change them (pre-flight M3).
  - The JSON of `ServiceLevels` has the keys `"Low"`, `"Medium"`, `"High"` and `"Critical"`. `Criticality` is {Low, Medium, High, Critical} (Locations.cs:44).
- **Site query filters** (pre-flight F6), next to `StockLevel`'s at `CmmsDbContext.cs` ~1568:
  - `b.Entity<StockRecommendation>().HasQueryFilter(SiteFilter, x => Stores.Any(s => s.Id == x.StoreId))`;
  - `b.Entity<StockLevelChangeLine>().HasQueryFilter(SiteFilter, x => Stores.Any(s => s.Id == x.StoreId))`;
  - `b.Entity<StockLevelChange>().HasQueryFilter(SiteFilter, x => StockLevelChangeLines.Any(l => l.ChangeId == x.Id && Stores.Any(s => s.Id == l.StoreId)))`. A change is visible when any of its lines is.
  - `ActivitySites.Own` adds `"StockLevelChange"`, or `ActivitySiteMapTests` fails.
- **Foreign keys** (pre-flight F8). `StockLevel` is not soft-deletable: store deletion (InventoryEndpoints.cs:170), the part edit (:302) and part deletion (:334) hard-delete it.
  - `StockRecommendation.StockLevelId` → `StockLevel` with `OnDelete(DeleteBehavior.Cascade)`, or no foreign key at all. **Never `Restrict`**: do not copy the `AssetHealth` pattern here.
  - `StockLevelChangeLine.StockLevelId` has **no** foreign key, so a line outlives its level and approval marks it SkippedGone.
  - Lines' `PartId` and `StoreId` may be `Restrict`, because parts and stores are soft-deleted.
  - `StockLevelChangeLine.ChangeId` → `StockLevelChange`: required, `Cascade`.
- **Name columns** (pre-flight F7): in `NameColumns.cs`, add `(typeof(StockLevelChange), nameof(StockLevelChange.ProposedByName), nameof(StockLevelChange.ProposedById))` and the same for `DecidedByName`/`DecidedById`.
- **Permission:** `Permissions.InventoryApproveLevels = "inventory.approveLevels"`. It is consumed by Tasks 5 and 9.

- [ ] **Step 1: Write the failing tests** in `StockOptimisationModelTests`:
  - `New_orgs_have_default_stock_settings`: the values above.
  - `Saving_general_settings_keeps_stock_settings`: set `Stock.HistoryMonths = 18`, save the general settings, and it is still 18. In Task 1, set the value directly in the database; Task 4 rewrites the test through `PUT /api/settings/stock` (pre-flight M10).
  - `Maintenance_manager_of_a_new_org_can_approve_levels`.
  - `Site_filters_hide_other_sites_rows` (pre-flight F6). Seed directly in the database, on two sites, one recommendation per site and one change with one line on each site, plus a second change with only a site-B line. A site-A context then sees:
    - only site A's recommendation;
    - only site A's line;
    - the first change, but not the second.
  - `Removing_a_level_keeps_change_lines_and_drops_its_recommendation` (pre-flight F8). Seed a level with a `StockRecommendation` and a `StockLevelChangeLine`. Remove the level through `PUT /api/parts/{id}` without it. The answer is 200, the recommendation is gone and the line is still there.
  - `HealthMathTests.End_of_life_is_null_when_expected_life_is_zero_or_less`: `EndOfLife(5m, 0m, today)` and `EndOfLife(5m, -1m, today)` → null.
  - `AssetHealthReadTests.An_expected_life_of_zero_counts_as_missing`: an asset with life 0, and an asset with no life of its own and a category life of 0, are both in the `"no-expected-life"` queue and in its count (pre-flight F9).
- [ ] **Step 2:** Run the new tests. Expected: FAIL, except `An_expected_life_of_zero_counts_as_missing`. That test is a regression pin and passes at once, because the queue already counts ≤ 0 (pre-flight F9).
- [ ] **Step 3:** Add the entities, settings, permission, AI member and configuration, with the site filters, the foreign keys, the `AuditScope` and `NameColumns` entries and the `ActivitySites` entry above. Generate the migration `StockOptimisation0380` and add the role SQL. For R28, edit only `HealthMath.EndOfLife` (pre-flight F9).
- [ ] **Step 4:** Run the class, the R28 tests and the guards: `FullyQualifiedName~StockOptimisationModelTests|FullyQualifiedName~HealthMathTests|FullyQualifiedName~AssetHealthReadTests|FullyQualifiedName~AuditScopeTests|FullyQualifiedName~NameColumnTests|FullyQualifiedName~OrganizationExportTests|FullyQualifiedName~SiteFilterSqlTests|FullyQualifiedName~FilterLeakTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~ActivityReviewTests|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~LocalizationFileTests|FullyQualifiedName~Permission` (pre-flight M2). `~Permission` only matches the dashboard and nameplate permission tests; the role is pinned by the new `Maintenance_manager_…` test. Expected: PASS. Then run `ClientDeletionTests` on its own.
- [ ] **Step 5:** Commit `feat(stock): model, settings, permission and migration for stock optimisation (0.38.0)`.

### Task 2: The pure arithmetic

**Files:**
- Create: `server/FourC.Cmms.Core/Inventory/StockMath.cs`.
- Test: `server/FourC.Cmms.Tests/StockMathTests.cs` (plain `[Fact]`, no database).

**Interfaces (consumes):** from Task 1, `StockSettings` (including the constant `StockSettings.MinHistoryMonths` = 3), `StockKind` and `LeadTimeSource` (pre-flight M3).

**Interfaces (produces), all `public static` in `StockMath`:**
- `decimal Z(decimal serviceLevel)` from the fixed table; any other value throws `ArgumentOutOfRangeException`.
- `IReadOnlyList<decimal> ServiceLevelChoices` = [90, 95, 97.5, 98, 99, 99.5], the z table's keys. Task 4's settings validation and Task 9's choices use this list, so a saved setting can never make `Z` throw (pre-flight M3).
- `double Phi(double k)`, 4 places. A&S 7.1.26 holds only for x ≥ 0, so use erf(−x) = −erf(x) for k < 0 (pre-flight M3).
- `record Demand(decimal Total, int CountedMonths, int CountedDays, int MonthsWithUse, decimal Daily, decimal DailySpread)` and `Demand Rates(IReadOnlyList<(int Days, decimal Use)> countedMonths)`.
  - **Daily** = max(Total, 0) ÷ CountedDays, and 0 when the list is empty. Returns in the window can exceed issues, and no month may be counted yet (pre-flight F2).
  - **σm** is the population standard deviation of the monthly uses.
  - **DailySpread** = σm ÷ √30.4375, and 0 when the list is empty.
  - **MonthsWithUse** counts the months with Use > 0.
- `record LeadTime(decimal Days, decimal Spread, LeadTimeSource Source, int Samples)` and `LeadTime Lead(IReadOnlyList<int> samples, int? catalogueDays, int? partDays, int defaultDays)`.
- `record Levels(decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity)`.
- `Levels Regular(decimal daily, decimal dailySpread, LeadTime lt, decimal z, decimal unitCost, StockSettings s, decimal? packSize, int? minPacks)`, following spec §4.1.
- `Levels Insurance(int n)` gives (n, n − 1, n, 1).
- `Levels WithInsuranceFloor(Levels l, int n)`: Min ≥ n, Reorder ≥ n − 1, Max = Reorder + ReorderQuantity.
- `Levels Stop` = (0, 0, 0, 0).
- `StockKind KindOf(KindInput i)`, with `record KindInput(bool Covered, bool EverMoved, bool EverUsed, int CountedMonths, int MonthsWithUse, decimal Daily, decimal OnHand, int DaysSinceLastUseOrStart, StockSettings S)` (`MonthsWithUse` added, pre-flight F1).
  - It follows the spec §4 table in order. Regular becomes Sporadic when `MonthsWithUse < 3`; the numbers are the same §4.1 numbers (pre-flight F1).
  - **A level that no row matches is New** (no numbers, "too soon"). This happens, for example, when d = 0, the level is not covered, it was used, and the last use was less than `SlowMovingDays` ago: use only in the current month, or only in the uncounted month of its history start (pre-flight F2).
- `record Outlook(decimal AverageValue, decimal? StockoutsPerYear)` and `Outlook Outlook(Levels levels, decimal daily, LeadTime lt, decimal dailySpread, decimal onHand, decimal unitCost)`, following §6.
  - `levels` is **never null** (pre-flight F3). The caller passes:
    - the current levels for "before";
    - the recommendation for "after";
    - for a row with no numbers (New, NotEnoughHistory), the current levels again for "after", so after = before.
  - Levels with ReorderQuantity 0 count as not re-ordered.
- Call `Regular` and `Outlook` with **named arguments**. Their argument orders differ, and `onHand` and `unitCost` are both `decimal` (pre-flight M3).

- [ ] **Step 1: Write the failing tests** (exact values):
  - `Z_table`: 95 → 1.6449, 99 → 2.3263; 96 → throws.
  - `Phi_pins`: the four Φ pins. Φ(−1) = 0.1587 exercises the symmetry for k < 0.
  - `Rates_example`: 12 months of 30 days with uses [10,12,8,10,10,10,10,10,10,10,10,10] → Total 120, Daily 0.3333…, σm = √(8/12) = 0.8165, DailySpread = 0.8165 ÷ √30.4375 = 0.1480 (4 places), MonthsWithUse 12.
  - `Rates_edge_cases` (pre-flight F2):
    - an empty list → CountedMonths 0, Daily 0, DailySpread 0, MonthsWithUse 0, and no exception;
    - [(30, 5), (30, −8), (30, 0)] → Total −3, Daily 0, MonthsWithUse 1.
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
  - `Insurance_floor`:
    - Regular (0, 0, 2, 2) with n = 1 → (1, 0, 2, 2);
    - Regular (0, 1, 3, 2) with n = 3 → **(3, 2, 4, 2)**: Min 3, Reorder max(1, 2) = 2, Max = 2 + 2 = 4. This case exercises the Max recompute (pre-flight F4).
  - `Kinds`, one assertion per spec row, including:
    - covered and never moved → CriticalInsurance;
    - never moved → New;
    - never used, started 100 days ago → New;
    - started 200 days ago (on hand > 0) → SlowMoving;
    - 800 days → Obsolete;
    - d = 0, on hand 0, 200 days → NoUse;
    - d > 0 with 2 counted months → NotEnoughHistory;
    - d > 0, 12 counted months, MonthsWithUse 2 → Sporadic; the same with MonthsWithUse 3 → Regular (pre-flight F1);
    - not covered, d = 0, ever used, last use 10 days ago, 12 counted months, on hand 5 → New. No row of the table matches it (pre-flight F2).
  - `Outlook_example`: before = levels (0, 5, 0, 10), daily 1, lead 10 days with lead spread 0, daily spread 0.5 → σLT 1.5811, cost 10.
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
- Modify:
  - `Features/PlatformJobs.cs` (add "Calculating stock levels" after the health job);
  - the sample-data load (`AdminEndpoints.cs` ~470). After the health call, add `await StockOptimisationService.TryRecalculateOrgAsync(sp, db.CurrentTenantId!.Value, DateTimeOffset.UtcNow, ct);` (pre-flight M10).
- Test: `server/FourC.Cmms.Tests/StockOptimisationServiceTests.cs`.

**Interfaces:**
- Consumes `StockMath` (Task 2), the entities with their site filters and foreign keys, and `StockSettings` (Task 1).
- Produces:
  - `static Task<StockRun> RecalculateOrgAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, CancellationToken ct, TimeSpan? wait = null)`. A busy gate throws `DomainException` 409, "Stock levels are being calculated. Try again in a minute." (with Arabic).
  - `record StockRun(int Levels, int WithNumbers, IReadOnlyDictionary<StockKind,int> ByKind, double Seconds)`.
  - `static Task<StockRun?> TryRecalculateOrgAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, CancellationToken ct)`. It logs and swallows a 409 or any failure (pre-flight M10).
  - `RunDailyAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)` covers every writable organization, skips one already calculated on its local today, and logs one success line with organizations, levels and seconds.
  - **Kinds:** a level that no §4 row matches is New (`StockMath.KindOf`, pre-flight F2).
  - **No-number rows:** for New and NotEnoughHistory, the "after" figures are worked out from the current levels, so ValueAfter = ValueBefore and StockoutsAfter = StockoutsBefore (pre-flight F3).
  - **No `AllSites()`:** the full-organization `FixedTenantContext` has no site limit, so `AllSites()` is unnecessary. Add none (pre-flight M4).
  - **`Facts`** (the recommendation's JSON column) is `record StockFacts` (pre-flight F14; M9 for `UnitCost`). Readers take every organization-wide fact from here, never from the ledger. Fields:
    - `IReadOnlyList<MonthUse> Months` (the counted months; `record MonthUse(string Month, decimal Use)`, Month as `"2026-11"`);
    - `int MonthsWithUse`;
    - `IReadOnlyList<int> LeadSamples` (the samples used, newest first, ≤ 24);
    - `string ClassRule` (`"flag"` | `"asset"` | `"unlinked"`);
    - `IReadOnlyList<string> ProtectedAssets` (≤ 5 asset numbers) and `int ProtectedAssetCount`;
    - `IReadOnlyList<UsedInStore> UsedIn`, with `record UsedInStore(Guid StoreId, string StoreName, string SiteName)`: the other stores, on any site, with use in the window;
    - `decimal UnitCost`, `decimal? PackSize`, `int? MinPacks`, `string OrderRule` (`"eoq"` | `"cover"`).
  - **The critical-spares check** (pre-flight F14), consumed by Tasks 4 and 6:
    - `internal static Task<List<CriticalSpareRow>> CriticalSparesAsync(IServiceProvider sp, Guid tenantId, IReadOnlyList<Guid>? siteIds, Guid? siteId, CancellationToken ct)`.
    - It is built in the service's own full-organization context from live levels, with serial-tracked parts counted in units.
    - It returns only rows whose site is in `siteIds` (the caller's `ITenantContext.SiteIds`; null means all) and, when given, equal to `siteId`.
    - This keeps "Only `StockOptimisationService` uses a full-organization `FixedTenantContext`" (GC).
    - `record CriticalSpareRow(Guid PartId, Guid SiteId, IReadOnlyList<StoreHolding> Stores, decimal OnHand, decimal RequiredMinimum, CriticalSpareStatus Status, string ClassRule, IReadOnlyList<string> ProtectedAssets, int ProtectedAssetCount, decimal LeadTimeDays, LeadTimeSource LeadTimeSource)`.
    - `record StoreHolding(Guid StoreId, decimal OnHand)`.
    - `enum CriticalSpareStatus { Ok = 1, BelowMinimum = 2, NoneHeld = 3 }`, serialized as names (pre-flight F19).
  - `internal static` fact loaders that **the service and its tests** use. Readers do not call them in a person's site-limited context (pre-flight F14):
    - monthly use per level;
    - first movement and last use per level;
    - lead-time samples per part;
    - class and covered sites per part, serial-tracked parts included.

  Each is one grouped query per organization (no per-level queries).

- [ ] **Step 1: Write the failing tests** (two-site organization seeded through the ledger API or `StockLedger.PostAsync`; dates relative to a fixed `now` in Africa/Cairo):
  - `Regular_level_traces_to_its_ledger`: 12 months of issues and 3 PO deliveries. The stored row equals `StockMath` on those facts: Kind, the four numbers, Actual lead time, 3 samples.
  - `Returns_reduce_use_and_receipts_adjustments_and_transfers_in_do_not_count`.
  - `Feeder_store_with_only_transfers_out_is_regular` (Review Focus 2).
  - `Kit_component_used_only_by_kit_assembly_is_regular` (Review Focus 2).
  - `Window_is_whole_months_before_the_current_month` (pre-flight F15). `StockTransaction.Date` is a `DateOnly`, so the test works with dates, not times of day.
    - `now` = 00:30 Africa/Cairo on 1 Dec 2026, which is 22:30 UTC on 30 Nov 2026.
    - The window is Dec 2025 – Nov 2026.
    - An issue dated 30 Nov 2026 counts.
    - An issue dated 1 Dec 2026 (local today) and one dated 30 Nov 2025 don't.
    - With the UTC date, the window would wrongly be Nov 2025 – Oct 2026.
  - `Use_only_in_the_current_month_is_new_not_slow` (pre-flight F2): history from 14 months ago, no use in the window, one issue dated today, on hand 5 → Kind New, no numbers.
  - `Critical_flag_alone_covers_every_site_with_a_level_and_gets_insurance` (Review Focus 1).
  - `Critical_by_asset_covers_only_that_assets_site`: the other site's level with no use is SlowMoving.
  - `New_and_never_moved_levels_get_no_numbers` (Review Focus 3). Their ValueAfter = ValueBefore and StockoutsAfter = StockoutsBefore (pre-flight F3).
  - `Facts_keep_the_trace` (pre-flight F14). The Regular level's `Facts` holds:
    - its 12 `Months`;
    - its 3 `LeadSamples`, including a delivery into a store on the other site;
    - `UsedIn` with the other site's store;
    - `ClassRule` and `ProtectedAssets` for a part on a Critical asset;
    - `UnitCost`.
  - `Critical_spares_check_uses_organization_wide_cover_and_filters_to_the_callers_sites` (pre-flight F14). Take a part with `IsCritical`, listed on a Critical asset on site B, with levels on sites A and B, plus a serial-tracked critical part.
    - With `siteIds` = [A], there is no row for that part on site A, because it is covered only on B.
    - With [B], there is a row for site B.
    - The serial part's on hand is its units in stock.
    - A covered site with no level is `NoneHeld`.
  - `Serial_kits_and_inactive_parts_get_no_row`.
  - `Recalculate_removes_rows_of_deleted_levels_and_clears_ai_text_when_numbers_change`. The level is removed through `PUT /api/parts/{id}`, which succeeds because no `Restrict` foreign key blocks it (pre-flight F8).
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
- Modify: endpoint registration; `server/FourC.Cmms.Tests/StockOptimisationModelTests.cs` (rewrite `Saving_general_settings_keeps_stock_settings` through the new endpoint, pre-flight M10).
- Test: `server/FourC.Cmms.Tests/StockOptimisationReadTests.cs`.

**Interfaces (consumes):**
- From Task 1: `StockRecommendation` with its site query filter (pre-flight F6). Readers get the site rule from the filter.
- From Task 2: `StockMath.ServiceLevelChoices` (pre-flight M3).
- From Task 3:
  - `StockFacts`, `MonthUse` and `UsedInStore`;
  - `StockOptimisationService.CriticalSparesAsync`, with `CriticalSpareRow`, `StoreHolding` and `CriticalSpareStatus`;
  - `StockRun`;
  - `RecalculateOrgAsync(..., wait: TimeSpan.Zero)`.
- Readers never call Task 3's fact loaders and add no `AllSites()`. Every organization-wide fact comes from `Facts` or `CriticalSparesAsync` (pre-flight F14).

**Interfaces (produces):** the routes and payloads in spec §9 and §12. The names below are shared: Tasks 5–9 use them exactly as written.
- **The filter and query** (pre-flight F20), used by the list, the totals, Excel, Task 5's propose and Task 6's report, with no copies:
  - `public sealed record StockFilter(Guid? SiteId, Guid? StoreId, Criticality? Class, StockKind? Kind, bool? CriticalSpare, string? Search, bool ChangesOnly, string Sort = "excess")`, with Sort one of `excess`, `stockouts` or `part`;
  - `internal static IQueryable<StockRecommendation> StockOptimisationReadEndpoints.Query(CmmsDbContext db, StockFilter f)`. It applies the filter and the sort; `ChangesOnly` compares with the live `StockLevel` four.
- **`GET /api/stock-optimisation?siteId&storeId&class&kind&criticalSpare&search&changesOnly&sort=excess|stockouts|part&page&pageSize`** → `{ total, totals, rows }`.
  - `totals` is `{ valueBefore, valueAfter, stockoutsBefore, stockoutsAfter, excess, toChange, byKind }`. `toChange` counts the rows in the filter that have numbers and whose recommended four differ from the current four. It feeds the fourth card (pre-flight F18).
  - Each row (pre-flight F19, F20) is: `{ id, stockLevelId, partId, partNumber, partName, storeId, storeName, siteId, siteName, kind, class, serviceLevel, monthlyUse, leadTimeDays, leadTimeSource, leadTimeSamples, current: { min, reorder, max, reorderQuantity }, recommended: { min, reorder, max, reorderQuantity } | null, valueBefore, valueAfter, stockoutsBefore, stockoutsAfter, excessValue, onHand, lastUseOn, isCriticalSpare, isCovered }`.
    - `id` is the recommendation's id (Task 5's `recommendationIds`).
    - `monthlyUse` = DailyUse × 30.4375.
    - Enums are names.
- **`GET /api/stock-optimisation/{stockLevelId}`** → the row plus three trace fields, all from `Facts`, so a site-limited reader sees the same trace as the stored numbers (pre-flight F14):
  - `months: [{ month, use }]` from `Facts.Months`;
  - `leadSamples: int[]` (≤ 24) from `Facts.LeadSamples`;
  - `why: [{ key, values }]`.
- **The why lines** (pre-flight F19): `internal static IReadOnlyList<WhyLine> StockWhy.Lines(StockRecommendation r, StockFacts f)`, with `record WhyLine(string Key, IReadOnlyDictionary<string, string> Values)`. Task 7's prompt uses this builder too. The web translates the keys:
  - `demand` {perMonth, months}; `sporadic` {monthsWithUse};
  - `leadActual` {days, samples}; `leadPlanned` {days, source: Catalogue|Part|Default};
  - `serviceLevel` {percent, class, rule, assets, more};
  - `insurance` {n}; `floor` {n};
  - `pack` {size, packs}; `eoq` {orderingCost, holdingRate}; `cover` {days};
  - `stop` {kind}; `tooSoon` {kind}.
- **`GET /api/stock-optimisation/slow`** → rows `{ id, stockLevelId, partId, partNumber, partName, storeId, storeName, siteId, siteName, kind, onHand, value, lastUseOn, usedIn: [{ storeId, storeName, siteName }] }`, following §5. `usedIn` comes from `Facts.UsedIn` (pre-flight F14, F19).
- **`GET /api/stock-optimisation/critical-spares?siteId`** → rows `{ partId, partNumber, partName, siteId, siteName, stores: [{ storeId, storeName, onHand }], onHand, requiredMinimum, status, classRule, protectedAssets, protectedAssetCount, leadTimeDays, leadTimeSource }`. `status` is `"Ok" | "BelowMinimum" | "NoneHeld"`. The rows come from `CriticalSparesAsync(sp, tenantId, ctx.SiteIds, siteId, ct)` (pre-flight F14, F19).
- **`GET /api/stock-optimisation.xlsx`** → the list through `Query`, ≤ 5,000 rows, with `ListExport.TruncatedHeader`. Keep this route as the spec names it (§9), even though 0.37.0 used `/asset-health/list.xlsx`. Don't rename it (pre-flight M6).
- **`POST /api/stock-optimisation/recalculate`**: `inventory.manage`; 0 s wait; 409 when busy; returns `StockRun`.
- **`GET`/`PUT /api/settings/stock`** (`settings.manage`). Validation messages per field, with Arabic. The PUT does not recalculate.
  - The JSON is `StockSettings` in camelCase, with `serviceLevels` keyed `"Low"`, `"Medium"`, `"High"` and `"Critical"`.
  - A service level must be one of `StockMath.ServiceLevelChoices` (pre-flight M3).

- [ ] **Step 1: Write the failing tests:**
  - `List_totals_cover_the_whole_filter_not_the_page`. `totals.toChange` counts the rows whose recommendation differs from the current four; equal rows and rows without numbers are not counted (pre-flight F18). Every row carries `id` and `stockLevelId` (pre-flight F20).
  - `Site_limited_storekeeper_sees_only_their_stores`, across the list, totals, slow list, critical spares and Excel (Review Focus 5). A site-A storekeeper sees no critical-spares row for a part covered only by a site-B asset (pre-flight F14).
  - `Critical_spares_rows_per_covered_site_with_status`: `"Ok"`, `"BelowMinimum"` and `"NoneHeld"`, a serial part counted in units, and a flag-only part.
  - `Slow_list_leaves_out_covered_levels_and_serial_parts` (Review Focus 1). `usedIn` lists another site's store for a site-limited reader too (pre-flight F14).
  - `Detail_trace_has_months_samples_and_why`. A site-limited reader's `leadSamples` equal the stored `Facts.LeadSamples`, including a delivery into another site's store. The `why` keys come from `StockWhy` (pre-flight F14, F19).
  - `Settings_validation`: SlowMovingDays 400 with HistoryMonths 12 → 400 "Must be at most 360 days (the history length)." Obsolete ≤ slow, and a service level outside `StockMath.ServiceLevelChoices` (e.g. 96), are refused too.
  - `Settings_save_does_not_recalculate`.
  - `Excel_is_capped_at_5000_with_the_truncation_header` (use a test hook like `RiskMost` in 0.37.0, as an `internal` parameter rather than a mutable static).
  - In `StockOptimisationModelTests`, rewrite `Saving_general_settings_keeps_stock_settings`: set `HistoryMonths = 18` through `PUT /api/settings/stock`, save the general settings, and it is still 18 (pre-flight M10).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus `FilterLeakTests` and `StockOptimisationModelTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level recommendation endpoints and settings (0.38.0)`.

### Task 5: Stock level changes and approvals

**Files:**
- Create: `Features/StockOptimisation/StockLevelChangeEndpoints.cs`.
- Modify (pre-flight F10):
  - `Features/MyApprovalsEndpoints.cs` (list Proposed changes for approvers, not their own);
  - `Features/AlertEndpoints.cs` (the bell count, ~40–44);
  - `Core/Identity/RoleHome.cs` (the "my-approvals" home card needs, ~50).
- Test: `server/FourC.Cmms.Tests/StockLevelChangeTests.cs`.

**Interfaces (consumes):**
- From Task 1: `Permissions.InventoryApproveLevels`, the entities, the site query filters (pre-flight F6) and the foreign keys (pre-flight F8).
- From Task 2: `StockMath.Outlook` (pre-flight M9).
- From Task 3: `StockFacts.UnitCost` (pre-flight M9).
- From Task 4: `StockFilter` and `StockOptimisationReadEndpoints.Query(db, f)`. The list row's `id` is the recommendation id (pre-flight F20).

**Interfaces (produces):**
- **`POST /api/stock-level-changes`**, with body `{ recommendationIds?: Guid[], filter?: StockFilter, note?: string }`. Needs `inventory.manage`.
  - A `filter` selects its rows through `StockOptimisationReadEndpoints.Query`; do not copy the filter block (pre-flight F20).
  - It returns the change, or with `NeedsApproval` off, the applied change.
  - It is refused with 400 when no line is left, or when there are more than 5,000 lines.
  - It is refused with 409 "Already in change SLC-000012." when a level is in another Proposed change. The check and the insert run in one transaction: serializable, or `UPDLOCK, HOLDLOCK` on the Proposed lines. So two proposals sent at once cannot both take a level (pre-flight M5).
  - New and NotEnoughHistory rows, and lines equal to the current levels, are dropped.
  - **Line figures** (pre-flight M9):
    - the old four are the live `StockLevel` four;
    - `ValueBefore`/`StockoutsBefore` are worked out again with `StockMath.Outlook`, from those levels, the recommendation's DailyUse, DailySpread, LeadTimeDays and LeadTimeSpread, and `Facts.UnitCost`;
    - `ValueAfter`/`StockoutsAfter` are the recommendation's.
- **`GET /api/stock-level-changes?status&page`** and **`GET /api/stock-level-changes/{id}?page`**, with the lines 100 to a page (pre-flight F19).
  - A change is `{ id, number, status, proposedById, proposedByName, proposedAt, decidedById, decidedByName, decidedAt, note, rejectReason, lineCount, lines: { total, rows } }`.
  - Each line is `{ id, stockLevelId, partId, partNumber, partName, storeId, storeName, old: { min, reorder, max, reorderQuantity }, new: { … }, result, valueBefore, valueAfter, stockoutsBefore, stockoutsAfter }`.
  - `result` is `"Pending" | "Applied" | "SkippedChanged" | "SkippedGone"`.
  - The site filter hides a change with no line on the person's sites (pre-flight F6).
- **`POST /api/stock-level-changes/{id}/approve`**, `…/reject` (`{ reason }`, required, ≤ 500) and `…/withdraw`.
  - Approve and reject need `inventory.approveLevels`.
  - Approve loads the change's lines through the site filter. If the visible lines are fewer than `LineCount`, it answers 403 (pre-flight F6).
  - A double approval is caught by `StockLevelChange.RowVersion`.
- **Numbers:** `SLC-000001`, per organization. Use `Numbering.NextAsync(db, "StockLevelChange", "SLC-", 6, exists, existingWithPrefix, ct)` (Numbering.cs:41, as contracts and purchase requests do) with the unique (TenantId, Number) index (pre-flight M8).
- **Apply:** in one transaction, load the tracked `StockLevel`s and set the four only where all four equal the old values. Each line gets Applied, SkippedChanged, or SkippedGone when its level no longer exists. Write one `AuditLog.Event`.
- **My approvals and the bell** (pre-flight F10):
  - `MyApprovals.Approves(mine)` is also true for `Permissions.InventoryApproveLevels`.
  - `MyApprovals.Lists` becomes `Lists(Requests, Orders, SentBack, StockLevelChanges)`, with `record StockLevelChangeItem(Guid Id, string Number, string ProposedByName, DateTimeOffset ProposedAt, int LineCount)`. The JSON field is **`stockLevelChanges`**. It holds the Proposed changes that are not the person's own, with every line visible to them, and only for holders of `inventory.approveLevels`.
  - In `AlertEndpoints`, `approvals = lists.Requests.Count + lists.Orders.Count + lists.StockLevelChanges.Count`. The JSON name `waitingForMyApproval` is unchanged.
  - `RoleHome` "my-approvals" needs `[[Permissions.PurchasingApprove, Permissions.PurchasingApproveRequests, Permissions.InventoryApproveLevels]]`.

- [ ] **Step 1: Write the failing tests:**
  - `Propose_then_approve_changes_the_levels_the_proposal_uses`: after approval, `GET /api/inventory/proposal` lists the level at the new re-order level.
  - `Proposer_cannot_approve_their_own_change`: 400, "You can't approve your own change." (with Arabic).
  - `Edited_level_is_skipped_others_apply` (Review Focus 4). A level removed after proposing (`PUT /api/parts/{id}` without it) is `SkippedGone` (pre-flight F8).
  - `Approver_limited_to_one_site_cannot_approve_another_sites_line`: 403, because fewer lines are visible than `LineCount`. A one-site person doesn't see a change whose lines are all on another site in `GET /api/stock-level-changes` (pre-flight F6).
  - `Needs_approval_off_applies_at_once`.
  - `Level_in_another_proposed_change_is_refused`.
  - `Propose_with_a_filter_takes_the_same_rows_as_the_list`: the lines equal the list rows for the same `StockFilter`, less the dropped ones (pre-flight F20).
  - `Line_before_figures_follow_the_current_levels`: edit a level after the calculation, then propose. The line's old four and `ValueBefore` follow the edited level (pre-flight M9).
  - `Reject_needs_a_reason_and_withdraw_is_only_for_the_proposer`.
  - `My_approvals_lists_proposed_changes_for_approvers_but_not_the_proposer` (pre-flight F10). A person whose role holds only `inventory.approveLevels`:
    - gets the change in `stockLevelChanges` of `GET /api/approvals/mine`;
    - gets `waitingForMyApproval` = 1 from `GET /api/alerts`;
    - may place the "my-approvals" home card.

    The proposer gets none of these.
  - `Approval_is_audited_as_part_edits_by_the_approver_with_one_summary_event`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus `MyApprovalsTests`, `AlertTests` and `RoleHomeTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock level changes with approval (0.38.0)`.

### Task 6: Reports

**Files:**
- Create: `Features/StockOptimisation/StockOptimisationReports.cs`.
- Modify: `Features/ReportEndpoints.cs` `Catalog` (two `ReportDef`s) and `Features/Dashboards/ReportRunner.cs` (two cases).
- Test: `server/FourC.Cmms.Tests/StockOptimisationReportTests.cs`. In `ReportArabicTests.DataColumns`, add entries that exempt only the name columns, as `stock-reorder` and `dormant-stock` do (pre-flight F16):
  - `["stock-recommendations"] = ["part", "store", "site"]`;
  - `["critical-spares"] = ["part", "site", "stores", "assets"]`.

  The sample data's stores, sites and parts have no Arabic names (SampleOperations.cs:120, 126). Every report except `out-of-limits` and `requester-satisfaction` must have rows (ReportArabicTests.cs:124).

**Interfaces (consumes):**
- From Task 4: `StockFilter` and `StockOptimisationReadEndpoints.Query(db, f)` for `stock-recommendations`, so its rows and order equal the list's. Do not copy the filter (pre-flight F20).
- From Task 3: `StockOptimisationService.CriticalSparesAsync(sp, tenantId, ctx.SiteIds, siteId, ct)` for `critical-spares`, with `CriticalSpareRow` and `CriticalSpareStatus` (pre-flight F14).

**Interfaces (produces):** `stock-recommendations` and `critical-spares`, following spec §11.
- **Column keys** (pre-flight F16):
  - `stock-recommendations`: `part`, `store`, `site`, `class`, `serviceLevel`, `monthlyUse`, `leadTime`, `leadSource`, `currentMin`, `currentReorder`, `currentMax`, `currentQuantity`, `newMin`, `newReorder`, `newMax`, `newQuantity`, `valueBefore`, `valueAfter`, `excess`, `kind`.
  - `critical-spares`: `part`, `site`, `stores`, `onHand`, `requiredMinimum`, `status`, `why`, `assets`, `leadTime`, `leadSource`.
  - `why` holds only CMX words (the class rule). `assets` holds the protected asset numbers, which are data. So class, kind, status, lead-time source and `why` stay checked and must be Arabic.
- **Bilingual:** part and site names go through `Bilingual.Pick(name, nameAr)`, and labels through `Translator.T`. (`Bilingual.Arabic` is only the language flag; the name helper is `Bilingual.Pick`. Pre-flight, section E.)
- Capped at 5,000 rows with "the first 5,000"; the summary counts all rows.

- [ ] **Step 1: Write the failing tests:**
  - `Recommendations_report_rows_equal_the_list`: same rows and order for the same filter.
  - `Critical_spares_report_equals_the_endpoint`.
  - `Reports_respect_site_limits`.
  - `Cap_and_notice` (internal parameter).
  - The Arabic report test covers both keys, with the two `DataColumns` entries above.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~StockOptimisationReportTests|FullyQualifiedName~ReportArabicTests`. No test class matches "ReportCatalog" (pre-flight F16). Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): stock recommendations and critical spares reports (0.38.0)`.

### Task 7: AI explanation

**Files:**
- Create: `Features/Ai/AiStockLevels.cs` (follow `AiDiagnose.cs` and `AiReport.cs`: JSON schema, `AiService.RunAsync`).
- Modify (required, not "if needed": the part-id test can't pass otherwise, pre-flight F13):
  - `Features/Ai/AiService.cs`: `RunAsync` gains `Guid? partId` and sets `AiCall.PartId`;
  - every existing caller passes `partId: null`: `AiReport.cs:136`, `AiDiagnose.cs:187`, `AiTranslate.cs:195`, `Specifications/NameplateReadingWorker.cs:146` and `FourC.Cmms.Tests/AiPoolTests.cs:40`.
- Test: `server/FourC.Cmms.Tests/AiStockLevelsTests.cs` (the fake AI client used by the existing AI tests).

**Interfaces (consumes):**
- From Task 1: `AiFeature.StockLevels` and `AiCall.PartId`.
- From Task 3: `StockFacts`.
- From Task 4: `StockWhy.Lines(StockRecommendation r, StockFacts f)` and `WhyLine`. The prompt's why lines are exactly the detail's (pre-flight F19).

**Interfaces (produces):**
- `Task<AiRun> AiService.RunAsync(AiFeature feature, Guid? workOrderId, Guid? workRequestId, Guid? partId, AiAsk ask, CancellationToken ct)` (pre-flight F13).
- `POST /api/stock-optimisation/{stockLevelId}/explain` → `{ text, cached }`.
  - Needs `inventory.view` (not the work-order permission that `AiReport` uses).
  - The handler runs inside `AiEndpoints.Guard`, so the existing answers come through unchanged (pre-flight F13):
    - AI off → **409** `AiService.SwitchedOff` ("The AI assistant is off for this organization.");
    - AI not set up → 409 `AiService.NotSetUp`;
    - over the allowance → 429 with the existing message.
  - Answers 400 for New and NotEnoughHistory.
- The prompt carries only this row's numbers, the why lines and the language, and asks for at most 3 sentences with no new numbers.
- `AiFeature.StockLevels` falls in the shared pool (`AiService.PoolOf`), so it counts against the monthly allowance.
- The answer is stored in `AiText`/`AiLanguage`/`AiAt`. A repeat request in the same language returns `cached: true` without a call. Another language makes a new call.

- [ ] **Step 1: Write the failing tests:**
  - `Explain_calls_ai_once_and_caches`.
  - `Explain_in_arabic_asks_in_arabic`.
  - `Explain_refused_when_ai_off_or_no_numbers`: AI off → **409** with `AiService.SwitchedOff`, not 403 (pre-flight F13); a New row → 400.
  - `Explain_counts_against_the_allowance_and_logs_part_id`: the `AiCall` has Feature `StockLevels` and `PartId` = the level's part.
  - `Over_limit_uses_the_existing_message`: 429 with the existing allowance message.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus the existing AI test classes (`AiReportTests`, `AiDiagnosisTests`, `AiTranslateTests`, `AiPoolTests`, `AiAllowanceTests`, `AiUsageTests`, `AiSettingsTests`), since `RunAsync`'s signature changed. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stock): AI explanation of a stock level recommendation (0.38.0)`.

### Task 8: Web — Recommendations

**Files:**
- Create:
  - `web/src/pages/inventory/StockLevelsTab.tsx`;
  - `web/src/pages/inventory/StockRecommendations.tsx` (filters, cards, table, drawer);
  - `web/src/pages/inventory/stockLevels.ts` (pure helpers);
  - tests `stockLevels.test.ts` and `StockRecommendations.test.tsx`.
- Modify: `web/src/pages/inventory/InventoryPage.tsx` (the "Stock levels" tab, `inventory.view`); `web/src/locales/en.json` and `ar.json`.

**Interfaces (consumes)**, with Task 4's names exactly:
- The list `{ total, totals: { valueBefore, valueAfter, stockoutsBefore, stockoutsAfter, excess, toChange, byKind }, rows }`. `toChange` feeds the fourth card (pre-flight F18).
- The row fields `id`, `stockLevelId`, `monthlyUse`, `current`, `recommended` (null for New and NotEnoughHistory), `kind` and the rest.
- The detail's `months: [{ month, use }]`, `leadSamples` and `why: [{ key, values }]`. The keys are `StockWhy`'s: `demand`, `sporadic`, `leadActual`, `leadPlanned`, `serviceLevel`, `insurance`, `floor`, `pack`, `eoq`, `cover`, `stop` and `tooSoon` (pre-flight F19).
- From Task 7: `POST …/{stockLevelId}/explain` → `{ text, cached }`. AI off is 409, shown with the existing error message (pre-flight F13).
- From Task 5: `POST /api/stock-level-changes`.
  - "Propose selected" sends `{ recommendationIds: row.id[] }`.
  - "Propose all in view" sends `{ filter }`, the current `StockFilter` fields (pre-flight F20).

**Interfaces (produces):**
- `stockLevels.ts`:
  - `whyLines(why, t) → string[]`, one translation key per `StockWhy` key (`stock.why.<key>`, en and ar) (pre-flight F19);
  - `kindLabel(kind, t)`;
  - `changeLabel(current, recommended) → 'up'|'down'|'same'|'stop'`;
  - `cardFigures(totals)`, four cards: value now → recommended, stock-outs now → recommended, excess, and `toChange` (pre-flight F18);
  - `monthBars(months)`, which returns no bars when every month is 0.
- `StockLevelsTab.tsx` holds the sub-tabs: Recommendations (this task); Slow and obsolete, Critical spares and Changes (Task 9 adds them to this file).

- [ ] **Step 1: Write the failing tests:**
  - **Helpers:**
    - `changeLabel` cases.
    - `whyLines` renders `leadActual` {days 21, samples 5} with its sample count, `leadPlanned` {days 14, source Catalogue} with its source, and `insurance` {n 1} (pre-flight F19).
    - `cardFigures` takes the fourth card from `totals.toChange` (pre-flight F18).
  - **Render:**
    - the cards show now → recommended;
    - the propose buttons are hidden without `inventory.manage`;
    - Explain is hidden when AI is off;
    - New and NotEnoughHistory rows (`recommended: null`) show "Too soon to recommend" with no numbers.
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
  - `web/src/pages/approvals/MyApprovalsPage.tsx` (the `stockLevelChanges` list);
  - `web/src/pages/inventory/StockLevelsTab.tsx`, created in Task 8: add the three sub-tabs (pre-flight M7);
  - `web/src/pages/settings/SettingsPage.tsx`, the settings menu. Add a `stock-optimisation` tab next to `asset-health` (line 84, `show: can(P.settingsManage)`, panel at ~134) (pre-flight M7).
  - `web/src/components/StockTxModal.tsx` (pre-flight F17). Move and Write off open this dialog, not `TransfersTab`.
    - `Defaults` gains `toStoreId?: string | null`, used in `setValues` (today it is always `null`, line 55).
    - Write off needs no new prop: `kind: 'adjust'` already defaults to the 'remove' direction (line 38).
  - `web/src/auth/AuthContext.tsx`: `P` gains `inventoryApproveLevels: 'inventory.approveLevels'` (pre-flight F11).
  - `web/src/components/menuModules.ts`: the approvals module becomes `anyOf: [P.purchasingApprove, P.purchasingApproveRequests, P.inventoryApproveLevels]`. In `menuModules.test.ts`, the pin at line 18 becomes `['approvals', ['purchasing.approve', 'purchasing.approveRequests', 'inventory.approveLevels']]` (pre-flight F11).
  - `web/src/pages/home/cards.ts:42`: 'my-approvals' needs `[[P.purchasingApprove, P.purchasingApproveRequests, P.inventoryApproveLevels]]` (pre-flight F11).
  - `web/src/pages/settings/AiUsageSettings.tsx` (pre-flight F21): add `'StockLevels'` to the feature filter list (line 98) and `ai.features.StockLevels` ("Stock level explanations", with Arabic) to the locales.
  - locales.

**Interfaces (consumes)**, with the producing tasks' names exactly:
- Task 4:
  - the slow rows' `usedIn: [{ storeId, storeName, siteName }]`;
  - the critical-spares rows' `status: "Ok" | "BelowMinimum" | "NoneHeld"`, `stores`, `classRule`, `protectedAssets` and `protectedAssetCount`;
  - the settings JSON, with `serviceLevels` keyed `"Low"`, `"Medium"`, `"High"` and `"Critical"` (pre-flight F19).
- Task 2: the choices 90, 95, 97.5, 98, 99 and 99.5 (`StockMath.ServiceLevelChoices`).
- Task 5:
  - changes `{ …, proposedById, lines: { total, rows } }`, with lines paged by `?page=`;
  - line `result: "Pending" | "Applied" | "SkippedChanged" | "SkippedGone"`;
  - My approvals' `stockLevelChanges` (pre-flight F10, F19).

- [ ] **Step 1: Write the failing tests:**
  - **Settings:** `validate` (slow ≤ history × 30, obsolete > slow, service-level choices) and `canSave`.
  - **Changes detail:**
    - it shows Applied, Skipped (changed since) and Skipped (level removed) for `SkippedGone`, per line;
    - approve and reject are hidden for the proposer (`proposedById` = me) and for people without `P.inventoryApproveLevels`; Withdraw shows only for the proposer.
  - **My approvals:** it shows `stockLevelChanges` with their count.
  - **Menu and home:** `menuModules` shows My approvals to a person holding only `inventory.approveLevels`, and so does the home 'my-approvals' card (pre-flight F11).
  - **Slow list:**
    - it hides Move and Write off without `inventory.transact`;
    - Move opens `StockTxModal` with `kind: 'transfer'` and `defaults { partId, part, storeId, toStoreId, quantity }`, where `toStoreId` is the first `usedIn` store;
    - Write off opens it with `kind: 'adjust'` and the row's on hand (pre-flight F17).
  - **Critical spares:** the status badges for `Ok`, `BelowMinimum` and `NoneHeld`.
  - **AI usage:** it lists and labels `StockLevels` (pre-flight F21).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the web tests for `pages/inventory`, `pages/settings`, `pages/approvals`, `pages/home` and `components`, plus `menuModules` and the locale tests. Expected: PASS. Don't use a `placeScreens` filter: no such test exists, and the run would fail with "no test files" (pre-flight F12).
- [ ] **Step 5:** Commit `feat(stock): slow stock, critical spares, changes and stock settings screens (0.38.0)`.

### Task 10: Docs and changelog

**Files:**
- Create: `docs/STOCK_OPTIMISATION.md` (the guide: what each number means, the formula table, kinds, critical spares, approval, settings, limits, "what it does not do").
- Modify:
  - `CHANGELOG.md` (`## [0.38.0] - <date>`, plain words, including the R28 fix and the migration name). R28 wording: an expected life of 0 or less no longer gives an end-of-life date; the "no expected life" check already counted such assets as missing (since 0.37.0), so only the date changed (pre-flight F9).
  - `docs/API.md` (the new routes from Tasks 4, 5 and 7, with the shared names: `StockFilter`, `toChange`, the `why` keys, `status` and `result` values, and `stockLevelChanges` in `GET /api/approvals/mine`) (pre-flight F18–F20, F10);
  - `docs/AI_ASSISTANT.md` (the new use; AI off answers the existing 409 message, pre-flight F13);
  - `docs/ASSET_HEALTH.md` (an expected life of 0 or less gives no end-of-life date; the queue already counted it as missing, pre-flight F9).
- The guide states the site rule. A site-limited reader sees only their stores, but the facts behind each number (lead-time samples, "used in" stores, covered sites) are organization-wide (pre-flight F14).

- [ ] **Step 1:** Write the docs.
- [ ] **Step 2:** Run the doc and locale tests (`FullyQualifiedName~Docs|FullyQualifiedName~Localization`). Expected: PASS. These match only `ApiDocsTests` (OpenAPI sign-in) and `LocalizationFileTests`; no test checks the docs' text. So also check by hand that `docs/API.md` lists every route in Tasks 4, 5 and 7 (pre-flight, section A row P21).
- [ ] **Step 3:** Commit `docs(stock): guide, changelog and API for stock optimisation (0.38.0)`.
