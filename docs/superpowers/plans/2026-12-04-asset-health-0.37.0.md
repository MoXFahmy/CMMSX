# CMX 0.37.0 Asset Health, Criticality and Risk Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every asset gets a 0–100 health score that traces to its contributors, a criticality assessment through an editable 5 × 5 matrix, and a risk shown as a heat map that matches the ranked list.

**Architecture:**
- **Pure arithmetic** lives in `server/FourC.Cmms.Core/Assets/HealthMath.cs`: contributors, weights, bands, risk, matrix and consequence.
- **`AssetHealthService`** scores an organization, or a set of its assets, with set-based queries in a full-organization context. It writes:
  - a current trace row per asset (`AssetHealth`);
  - a lean daily row (`AssetHealthDay`).
- **Readers.** The daily job, "Recalculate now" and the edit endpoints all call the service. Every reader uses the same current row: the asset page, the map, the list, the reports.
- **Folders.** New server code goes in `server/FourC.Cmms.Api/Features/Health/` (namespace `FourC.Cmms.Api.Features.Health`). Entities go in `server/FourC.Cmms.Core/Assets/Health.cs`.

**Tech Stack:**
- ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server.
- xUnit + `SkippableFact` + `ApiFixture` + `Loop` helpers (see `AbcTests.cs`).
- React 19 + Mantine 8 (+ @mantine/charts) + react-query + Vitest (no DOM: `renderHtml`).

**Spec:** `docs/superpowers/specs/2026-12-04-asset-health-0.37.0-design.md` (commit f049626), decided under the owner's go-ahead of 4 Dec 2026.
- "§N" means the spec's section "The design" §N; "Scales" means its "Shared scales (exact values)". Read the spec before any task.
- Plan against main e8cea25 (Release v0.36.0).

**Build method:** subagent-driven, then release on green (the owner's go-ahead).

## Global Constraints

- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/asset-health-0.37.0`, branch `feature/asset-health-0.37.0`.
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
- **Words:** every user-visible text has Arabic, in server `Localization/ar.json` and web `ar.json`. No key may be repeated in an object.
- **Whole-model guards:** every new table and column passes:
  - GuardFilterLiftTests;
  - AuditScopeTests;
  - NameColumnTests;
  - ClientDeletionTests and OrganizationExportTests;
  - SiteFilterSqlTests and FilterLeakTests;
  - ArabicCoverageTests and LocalizationFileTests.
- **The level stays.**
  - `Criticality` enum, its JSON name `criticality`, and `AssetInput` are unchanged; `AssetInput` gets no new fields.
  - An assessed asset's level is always matrix[consequence, likelihood].
- **Exact values (spec "Scales" and §3):**
  - Consequence 1–5. An asset's consequence is the highest rated axis. Not assessed: Low 2, Medium 3, High 4, Critical 5.
  - Default matrix by p = c × l: p ≤ 4 Low; 5–9 Medium; 10–14 High; ≥ 15 Critical. Index = (likelihood − 1) × 5 + (consequence − 1).
  - Health bands and likelihood: 80–100 Good 1; 60–79 Fair 2; 40–59 Poor 3; 20–39 Very poor 4; 0–19 Failing 5.
  - Risk = consequence × likelihood from health. Bands: ≤ 4 Low; 5–9 Medium; 10–14 High; ≥ 15 Very high.
  - Contributor keys, in this order: `age`, `pm`, `breakdowns`, `readings`, `backlog`, `downtime`, `cost`, `steps`.
  - Default weights 3, 2, 3, 2, 1, 2, 1, 1. Each weight is 0–10, and not all zero.
  - MRR flag default 30 (range 1–500).
  - Window 365 days; breakdown halves 182 days; old backlog more than 30 days; history kept 1,100 days.
- **Scored assets:** all except Disposed and spare units (`AssetEndpoints.NotSpareUnit`). Deleted assets are already filtered out.
- **Organization time:** "today" is the organization's day (`OrganizationTime.Today(now, zone)`), never the UTC date.
- **Limits:**
  - bulk assess 1–500 ids;
  - 50 links per asset;
  - list `pageSize` ≤ 100;
  - Excel ≤ 5,000 rows;
  - trend `days` 7–365;
  - "what stops" depth 10 and 200 assets.
- **Permissions:** no new permissions.
  - View: `AssetsView`.
  - Assess, links, health inputs and refresh: `AssetsEdit`.
  - Settings and recalculate: `SettingsManage`.
  - Money in health: `WorkOrdersView`.
- **Data scope:**
  - Readers use the person's own site filters.
  - Only `AssetHealthService` uses a full-organization `FixedTenantContext`. No new `AllSites()`/`IgnoreQueryFilters()` statement unless it is allowlisted with a reason.

## Review Focus

1. **A site-limited viewer** sees only their sites in the map, list, Excel, trend, queues, both reports and links. A link to an asset on another site is invisible to them. Tests use a two-site organization with a one-site user (Tasks 5, 6, 7).
2. **The trace adds up.**
   - For any scored asset, the points lost add up to 100 − health, within 0.5.
   - The stored sub-scores equal the formulas on the asset's own records.
   - The map's per-cell and per-band counts equal the list's (Tasks 3, 6).
3. **Organization time at day edges.** In an Africa/Cairo organization, a breakdown at 22:30 UTC on 31 May counts in the local 1 June window, and the daily job's "already done today" uses the local day (Task 3).
4. **The assessed level survives other edits.** The asset form PUT, bulk "set criticality" and the import keep the derived level. A matrix change re-levels assessed assets with a history entry each (Task 4).
5. **Assets that come and go.**
   - Disposed, deleted and spare-unit assets have no current row and are not counted as "not scored".
   - An asset added since the last run shows "Not calculated yet" and can be calculated on its own.
   - An organization with no assets runs cleanly (Tasks 3, 6).

---

### Task 1: Model, settings and migration

**Files:**
- Create: `server/FourC.Cmms.Core/Assets/Health.cs`.
- Modify:
  - `Core/Assets/Assets.cs` (new Asset and AssetCategory columns);
  - `Core/Tenancy/Tenant.cs` (`HealthSettings`);
  - `Core/Data/CmmsDbContext.cs` (sets, configuration, site filters, `CompressedTables`);
  - `Core/Auditing/AuditScope.cs` (`Excluded`);
  - the asset category endpoints and the web category form (`ExpectedLifeYears`).
- Migration: `WT=$WT $H/cmx-ef AssetHealth0370` (it writes the Designer file and updates the snapshot).
- Test: `server/FourC.Cmms.Tests/AssetHealthModelTests.cs`.

**Interfaces (produces):**
- `public enum AssetLinkKind { Feeds = 1, Drives = 2, BacksUp = 3 }`.
- `public class AssetLink : TenantEntity { Guid FromAssetId; Guid ToAssetId; AssetLinkKind Kind; string? Note /*≤200*/ }`, with a unique (TenantId, FromAssetId, ToAssetId, Kind) filtered on `[IsDeleted] = 0`.
- `public class AssetHealth : Entity, ITenantOwned`:
  - `Guid TenantId`, `Guid AssetId` (unique per tenant);
  - `DateOnly Day`, `DateTimeOffset CalculatedAt`;
  - `byte? Health`, `byte? Likelihood`, `byte Consequence`, `byte? Risk`, `Criticality Criticality`;
  - `byte? AgeScore, PmScore, BreakdownsScore, ReadingsScore, BacklogScore, DowntimeScore, CostScore, StepsScore`;
  - `string Weights` (nvarchar(40)), `string Facts` (nvarchar(max) JSON), `decimal? Mrr` (9,1).
- `public class AssetHealthDay : Entity, ITenantOwned { Guid TenantId; Guid AssetId; DateOnly Day; byte? Health; byte? Likelihood; byte Consequence; byte? Risk }`, unique (TenantId, AssetId, Day).
- `Asset`:
  - `byte? SafetyConsequence, ProductionConsequence, CostConsequence, EnvironmentConsequence, FailureLikelihood`;
  - `decimal? ReplacementCost` (18,2);
  - `decimal? AgeAdjustYears` (5,2).
- `AssetCategory.ExpectedLifeYears` (decimal? 5,1).
- `public class HealthSettings { int[] Weights = [3,2,3,2,1,2,1,1]; List<Criticality> Matrix = <default 25>; int MrrFlagPercent = 30; }` and `TenantSettings.Health = new()`.
- **Database configuration:**
  - FKs from `AssetHealth`, `AssetHealthDay` and `AssetLink` (both ends) to `Asset`, `OnDelete(Restrict)` like `DowntimeEvent`.
  - Site filters: `AssetHealth`/`AssetHealthDay` use `Assets.Any(a => a.Id == x.AssetId)`. `AssetLink` uses both `Assets.Any(... FromAssetId)` and `Assets.Any(... ToAssetId)`.
  - `CompressedTables` adds `AssetHealthDays` and `AssetHealth`.
  - `AuditScope.Excluded` adds `AssetHealth` and `AssetHealthDay`. `AssetLink` is recorded, because it is a `TenantEntity`.

- [ ] **Step 1: Write the failing tests** in `AssetHealthModelTests`:
  - `Category_expected_life_round_trips`: POST and PUT a category with `expectedLifeYears: 12.5`, then GET returns 12.5.
  - `Category_expected_life_out_of_range_is_refused`: 0.4 and 101 → 400 with the field message "Enter between 0.5 and 100 years." (with Arabic).
  - `New_orgs_have_default_health_settings`: the tenant settings `Health.Weights` equal `[3,2,3,2,1,2,1,1]`, `Matrix.Count == 25`, `MrrFlagPercent == 30`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-test "FullyQualifiedName~AssetHealthModelTests"`. Expected: FAIL (no field).
- [ ] **Step 3:** Add the entities, columns, settings and configuration above. Add the category input and output field, and the web category form's number input "Expected life (years)" with Arabic. Generate the migration `AssetHealth0370`.
- [ ] **Step 4:** Run the class plus the guards: `FullyQualifiedName~AssetHealthModelTests|FullyQualifiedName~AuditScopeTests|FullyQualifiedName~NameColumnTests|FullyQualifiedName~OrganizationExportTests|FullyQualifiedName~SiteFilterSqlTests|FullyQualifiedName~GuardFilterLift`. Expected: PASS. Then run `ClientDeletionTests` on its own.
- [ ] **Step 5:** Commit `feat(health): model, settings and migration for asset health (0.37.0)`.

### Task 2: The pure arithmetic

**Files:**
- Create: `server/FourC.Cmms.Core/Assets/HealthMath.cs`.
- Test: `server/FourC.Cmms.Tests/HealthMathTests.cs` (plain `[Fact]`, no database).

**Interfaces (produces), all `public static`:**
- `HealthKeys.All` = `["age","pm","breakdowns","readings","backlog","downtime","cost","steps"]`.
- Sub-scores, by `HealthMath`. Each is rounded half away from zero; null = no data:
  - `byte? AgeScore(decimal? effectiveAge, decimal? expectedLife)`;
  - `byte? PmScore(int counted, int onTime, int overdueNow)`;
  - `byte BreakdownsScore(int n365, int last182, int prev182)`;
  - `byte? ReadingsScore(int points, int alarms, int alerts)`;
  - `byte BacklogScore(int open, int old)`;
  - `byte? DowntimeScore(double plannedHours, double downHours)`;
  - `byte? CostScore(decimal c1, decimal c0)`;
  - `byte? StepsScore(int ok, int notOk)`.
- Combining, also `HealthMath`:
  - `HealthResult Combine(IReadOnlyList<byte?> scoresInKeyOrder, IReadOnlyList<int> weights)` with `record HealthResult(byte? Health, IReadOnlyList<ContributorLoss> Losses)` and `record ContributorLoss(string Key, byte? Score, int Weight, double PointsLost)`. Losses are sorted by `PointsLost` descending; contributors with no data or weight 0 are left out of `Losses`.
  - `byte? LikelihoodFromHealth(byte? health)`;
  - `string HealthBand(byte health)`, returning `"good"|"fair"|"poor"|"veryPoor"|"failing"`;
  - `byte? Risk(byte consequence, byte? likelihood)`;
  - `string RiskBand(int risk)`, returning `"low"|"medium"|"high"|"veryHigh"`.
- Age, end of life and MRR, also `HealthMath`:
  - `decimal? EffectiveAge(DateOnly? commissionedOn, decimal? adjustYears, DateOnly today)`: days/365.25, plus the adjustment, floored at 0, 1 decimal;
  - `DateOnly? EndOfLife(decimal? effectiveAge, decimal? expectedLife, DateOnly today)`: today + (life − age) × 365.25 days, rounded to a whole day;
  - `(decimal? Mrr, string? Source) Mrr(decimal c1, decimal? replacementCost, decimal? purchasePrice)`: Source is `"replacement"|"purchase"`; null when the cost is missing or 0; 1 decimal.
- `Consequence`:
  - `bool IsAssessed(Asset a)`;
  - `byte Of(Asset a)`;
  - `byte FromLevel(Criticality c)`.
- `CriticalityMatrix`:
  - `IReadOnlyList<Criticality> Default`;
  - `Criticality LevelOf(IReadOnlyList<Criticality> matrix, byte consequence, byte likelihood)`;
  - `bool IsValid(IReadOnlyList<Criticality>? m)` (25 defined values).

- [ ] **Step 1: Write the failing tests** with exactly these cases:
  - **Age** (age, life → score):
    - (6, 12) → 100;
    - (9, 12) → 70;
    - (12, 12) → 40;
    - (15, 12) → 20;
    - (18, 12) → 0;
    - (30, 12) → 0;
    - (null, 12) → null;
    - (5, null) → null;
    - (5, 0) → null.
  - **PM** (counted, onTime, overdue → score):
    - (10, 7, 1) → 50;
    - (0, 0, 2) → 60;
    - (0, 0, 0) → null;
    - (4, 4, 0) → 100;
    - (2, 0, 3) → 0.
  - **Breakdowns** (n, last, prev → score):
    - (4, 3, 1) → 30;
    - (0, 0, 0) → 100;
    - (2, 1, 1) → 70;
    - (8, 5, 3) → 0.
  - **Readings** (points, alarms, alerts → score):
    - (3, 1, 1) → 40;
    - (0, 0, 0) → null;
    - (2, 0, 0) → 100.
  - **Backlog** (open, old → score):
    - (2, 1) → 60;
    - (0, 0) → 100;
    - (7, 3) → 0.
  - **Downtime** (planned, down → score):
    - (1000, 35) → 65;
    - (1000, 0) → 100;
    - (0, 0) → null;
    - (100, 50) → 0.
  - **Cost** (c1, c0 → score):
    - (1500, 1000) → 75;
    - (500, 1000) → 100;
    - (3000, 1000) → 0;
    - (100, 0) → null.
  - **Steps** (ok, notOk → score):
    - (9, 1) → 80;
    - (0, 0) → null;
    - (1, 1) → 0.
  - **Combine:** scores `[70, 50, 30, null, 60, 65, 75, 80]` with the default weights:
    - health = round((3·70+2·50+3·30+1·60+2·65+1·75+1·80)/13) = round(745/13 = 57.31) = 57;
    - the first loss is `breakdowns`, at 3/13 × 70 = 16.15;
    - the sum of `PointsLost` is 42.69 ± 0.01.
    - All null → `Health == null`.
    - Weights all 0 except `steps` = 1, with steps 80 → 80.
  - **Likelihood:**
    - 100 → 1;
    - 80 → 1;
    - 79 → 2;
    - 40 → 3;
    - 39 → 4;
    - 19 → 5;
    - null → null.
  - **Risk** (risk → band):
    - 4 → low;
    - 5 → medium;
    - 9 → medium;
    - 10 → high;
    - 14 → high;
    - 15 → veryHigh.
  - **Default matrix** (consequence, likelihood → level):
    - (5, 1) → Medium;
    - (3, 3) → Medium;
    - (2, 5) → High;
    - (4, 4) → Critical;
    - (1, 4) → Low;
    - (5, 5) → Critical.
  - **Consequence:**
    - an asset with production 4, safety 2 and likelihood 3 → assessed, `Of` = 4;
    - an asset with only likelihood → not assessed, and `Of` follows the level;
    - `FromLevel`: Low 2, Medium 3, High 4, Critical 5.
  - **Effective age:** commissioned 2016-06-01, today 2026-06-01, adjustment −3 → 7.0; with adjustment −20 → 0.
  - **MRR:**
    - (15000, 150000, null) → (10.0, "replacement");
    - (15000, null, 100000) → (15.0, "purchase");
    - (15000, null, null) → (null, null).
- [ ] **Step 2:** Run `FullyQualifiedName~HealthMathTests`. Expected: FAIL (no types).
- [ ] **Step 3:** Implement them in `HealthMath.cs`, with the formulas exactly as in the spec's §3 table.
- [ ] **Step 4:** Run again. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): health, risk and criticality arithmetic (0.37.0)`.

### Task 3: AssetHealthService, the daily job and Recalculate now

**Files:**
- Create: `Features/Health/AssetHealthService.cs`.
- Modify:
  - `Features/PlatformJobs.cs` (a daily line "Calculating asset health");
  - route mapping for `POST /api/asset-health/recalculate`, in a new `Features/Health/HealthAdminEndpoints.cs`;
  - `Localization/ar.json`.
- Test: `AssetHealthServiceTests.cs`.

**Interfaces:**
- Consumes `HealthMath`, `Consequence`, `CriticalityMatrix` and the Task 1 entities.
- Produces:
  - `public sealed record HealthRunResult(int Assets, int Scored, double Seconds)`;
  - `AssetHealthService.RecalculateOrgAsync(IServiceProvider sp, Guid tenantId, Guid? userId, string? userName, CancellationToken ct) → HealthRunResult`. This is the full organization: it takes the per-tenant lock with `WaitAsync(0)`, or throws `DomainException("A recalculation is already running.")`, which maps to 409;
  - `AssetHealthService.RefreshAsync(IServiceProvider sp, Guid tenantId, IReadOnlyCollection<Guid> assetIds, CancellationToken ct) → HealthRunResult`. It waits for the same lock for up to 60 s;
  - `AssetHealthService.RunDailyAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)`;
  - `internal static Task<HealthRunResult> CalculateAsync(CmmsDbContext fullOrgDb, Guid tenantId, DateOnly today, IReadOnlyCollection<Guid>? assetIds, CancellationToken ct)`.
- Each public entry point builds its own `new CmmsDbContext(options, new FixedTenantContext(tenantId, userId, userName, source: "Job"|"Settings"))`. It never uses the request's context.
- **Query rule:** one grouped query per contributor for the whole organization, or for the given ids. No query per asset. Downtime uses `DowntimeMath.Measure` in memory, with the same arguments as `ReportEndpoints.MeasureAsset`.
- **Which work orders count:**
  - for `pm`, `breakdowns` and `backlog`: `AssetId` or a `WorkOrderAsset` row;
  - for cost: the work order's own `AssetId` only, with the same cost lines as `CostLinesAsync`.
- **Writes:**
  - a full run deletes the organization's `AssetHealth` rows and today's `AssetHealthDay` rows, then inserts both, in batches of 1,000;
  - a set run replaces only those assets' rows and upserts their day rows;
  - a full run also deletes `AssetHealthDay` rows with `Day < today − 1100`.
- **`Facts` JSON keys:**
  - `age{effectiveAge,expectedLife}`;
  - `pm{counted,onTime,overdue}`;
  - `breakdowns{n,last,prev}`;
  - `readings{points,alarms,alerts}`;
  - `backlog{open,old}`;
  - `downtime{planned,down}`;
  - `cost{c1,c0}`;
  - `steps{ok,notOk}`;
  - top level: `endOfLife`, `mrr`, `replacementCost`, `replacementSource`, `c1`.
- **Daily job:**
  - It visits writable tenants, `Writable()` with `SignUpPendingSince == null`, as `AbcService.RunMonthlyAsync` does.
  - It skips a tenant that already has an `AssetHealthDay` row for its local today.
  - It wraps each tenant in a try/catch that logs the exception type and the tenant id.

- [ ] **Step 1: Write the failing tests.** Set records up through the API where possible; back-date them through a scoped `CmmsDbContext` as other tests do.
  - `Scores_match_the_formulas_for_one_asset`. Set up an asset with:
    - commissioned 9 years ago, expected life 12;
    - 4 breakdowns (3 in the last 182 days);
    - 2 open corrective work orders (1 created 40 days ago);
    - a measurement point with a latest reading in alarm, and another in alert;
    - 9 Ok and 1 NotOk checklist answers;
    - costs of 1,500 this year and 1,000 the year before.
    - After `POST /api/asset-health/recalculate`, the row holds age 70, breakdowns 30, backlog 60, readings 40, steps 80 and cost 75; `Health` equals `HealthMath.Combine` of the stored scores; the `Facts` counts match.
  - `Running_twice_the_same_day_keeps_one_row_each`.
  - `Disposed_spare_and_deleted_assets_get_no_row`.
  - `Organization_with_no_assets_runs`: it returns `Assets == 0` and no exception.
  - `Cairo_day_edge`: an organization in Africa/Cairo with a breakdown at 22:30 UTC on (local today − 183 days) counts it in `last` when it is 183 days back in UTC but 182 days back locally.
  - `Daily_job_skips_an_org_already_done_today_and_trims_old_history`: insert a day row 1,101 days old; it is gone after a run.
  - `Recalculate_needs_settings_manage`: a technician gets 403.
  - `Refresh_replaces_only_the_given_asset`.
  - `Second_full_run_while_one_runs_is_refused`: call `RecalculateOrgAsync` twice concurrently with a test hook that holds the first run; the second throws the message above.
- [ ] **Step 2:** Run `FullyQualifiedName~AssetHealthServiceTests`. Expected: FAIL.
- [ ] **Step 3:** Implement the service, the job line and the endpoint (returning `{ assets, scored, seconds }`), with Arabic for the message.
- [ ] **Step 4:** Run the class, then `GuardFilterLift|AuditScopeTests|ArabicCoverage`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): asset health service, daily job and recalculate (0.37.0)`.

### Task 4: Criticality assessment, health inputs and settings

**Files:**
- Create: `Features/Health/CriticalityEndpoints.cs` and `Features/Health/HealthSettingsEndpoints.cs`.
- Modify:
  - `Features/AssetEndpoints.cs` (the save path and bulk keep the derived level; bulk returns `keptAssessed`);
  - `Features/Import/SheetImporters.cs` (keeps the derived level);
  - `Localization/ar.json`.
- Test: `CriticalityTests.cs`.

**Interfaces:**
- Consumes `CriticalityMatrix`, `Consequence` and `AssetHealthService.RefreshAsync` / `RecalculateOrgAsync`.
- Produces:
  - `PUT /api/assets/{id}/criticality { safety, production, cost, environment, likelihood }` → `{ criticality, assessed, consequence }`;
  - `POST /api/assets/criticality/bulk { ids, safety, production, cost, environment, likelihood }` → `{ updated }`;
  - `PUT /api/assets/{id}/health-inputs { replacementCost, ageAdjustYears }`;
  - `POST /api/assets/{id}/health/refresh`;
  - `GET`/`PUT /api/settings/health { weights[8], matrix[25], mrrFlagPercent }`. The PUT returns `{ relevelled, recalculated: HealthRunResult }`.
- Messages (each with Arabic):
  - "Choose a rating from 1 to 5.";
  - "Give at least one contributor a weight.";
  - "Weights run from 0 to 10.";
  - "The matrix needs 25 cells, each a level.";
  - "Enter between 1 and 500 per cent.";
  - "Choose between 1 and 500 assets.";
  - "Enter a cost of 0 or more.";
  - "Enter between −50 and 50 years."
- **Behaviour:**
  - Writes are tracked through `SaveChanges`, so the history log records them. They take no `RowVersion`.
  - After each criticality, bulk or health-inputs save, call `RefreshAsync` for the changed ids.
  - The settings PUT uses the `SettingsDiff` keep pattern with a "SettingsChanged" event. On a matrix change it re-levels assessed assets in a full-organization context, `FixedTenantContext(tenantId, userId, userName, source: "Settings")`, in batches of 500, then calls `RecalculateOrgAsync`.

- [ ] **Step 1: Write the failing tests:**
  - `Assessing_sets_the_level_from_the_matrix`: production 4 + likelihood 3 → High (p = 12); the asset GET shows `criticality: "High"`; an `AuditEntries` row records the change.
  - `Clearing_keeps_the_level_as_hand_set`.
  - `A_rating_of_6_is_refused`, with the message in English and in Arabic.
  - `Asset_form_save_keeps_the_assessed_level`: PUT the asset with `criticality: "Low"` → still High.
  - `Bulk_set_criticality_keeps_assessed_assets`: `keptAssessed == 1`.
  - `Import_update_keeps_the_assessed_level`.
  - `Bulk_assess_applies_to_visible_assets_only`: a site-limited user; the asset on the other site is untouched; `updated` counts only the visible ones.
  - `Bulk_assess_over_500_is_refused`.
  - `Matrix_change_relevels_with_history`: set cell (c 4, l 3) to Critical → the asset becomes Critical with an audit entry, and `relevelled == 1`.
  - `All_zero_weights_are_refused`.
  - `Settings_need_settings_manage`.
  - `Assessing_refreshes_the_health_row`: the `AssetHealth.Consequence` of the asset becomes 4 at once.
  - `Health_inputs_ranges`.
- [ ] **Step 2:** Run `FullyQualifiedName~CriticalityTests`. Expected: FAIL.
- [ ] **Step 3:** Implement as above.
- [ ] **Step 4:** Run the class, then the existing asset, import and bulk classes: `FullyQualifiedName~AssetTests|FullyQualifiedName~ImportTests|FullyQualifiedName~ArabicCoverage`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): criticality assessment, matrix and health settings (0.37.0)`.

### Task 5: Asset relationships and what stops

**Files:**
- Create: `Features/Health/AssetLinkEndpoints.cs`.
- Test: `AssetLinkTests.cs`.

**Interfaces (produces):**
- `GET /api/assets/{id}/links` → `{ feeds[], drives[], fedBy[], drivenBy[], backsUp[], backedUpBy[], stops[] }`. Each item is `{ linkId, assetId, assetNumber, name, consequence }`. `stops` items are `{ assetId, assetNumber, name, consequence, depth }`.
- `POST /api/assets/{id}/links { toAssetId, kind, note }` → `{ id }`.
- `DELETE /api/asset-links/{id}`.
- `internal static Task<StopsResult> AssetLinks.StopsAsync(CmmsDbContext db, Guid assetId, CancellationToken ct)` with `record StopsResult(IReadOnlyList<StopItem> Stops, IReadOnlyList<Guid> BackedUpBy)`. Task 6 uses it for the `below-what-stops` queue.
- Consequence is always `Consequence.Of(asset)`.
- Messages (each with Arabic):
  - "An asset cannot be linked to itself.";
  - "These assets are already linked that way.";
  - "An asset can have up to 50 links."

- [ ] **Step 1: Write the failing tests:**
  - `Links_of_each_kind_show_from_both_ends`.
  - `Self_link_duplicate_and_51st_are_refused`.
  - `Link_to_an_asset_you_cannot_see_is_not_found`.
  - `Stops_follow_feeds_and_drives`: A feeds B and B drives C → A stops [B (depth 1), C (depth 2)].
  - `A_backup_means_nothing_stops`: D backs up A → `stops` is empty and `backedUpBy` = [D]. If D is Disposed, A stops [B, C] again.
  - `A_cycle_terminates`: A feeds B and B feeds A.
  - `Site_limited_user_does_not_see_a_link_to_the_other_site`.
  - `Delete_soft_deletes_and_records_history`.
- [ ] **Step 2:** Run `FullyQualifiedName~AssetLinkTests`. Expected: FAIL.
- [ ] **Step 3:** Implement. The walk is breadth first with a visited set, depth 10 and 200 assets.
- [ ] **Step 4:** Run the class, then `FilterLeakTests|SiteFilterSqlTests|ArabicCoverage`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): asset relationships and what stops (0.37.0)`.

### Task 6: Reading health: asset, map, list, trend, quality

**Files:**
- Create: `Features/Health/AssetHealthReadEndpoints.cs`.
- Test: `AssetHealthReadTests.cs`.

**Interfaces (produces), shapes as in spec §6:**
- `GET /api/assets/{id}/health` → `{ asOf, health, band, likelihood, consequence, consequenceSource: "assessment"|"level", risk, riskBand, contributors[{key, score, weight, pointsLost, facts}], assessment{safety,production,cost,environment,likelihood,assessed,criticality}, effectiveAge, expectedLife, endOfLife, mrr, mrrSource, mrrFlag, money?{c1,c0,replacementCost}, trend[{day,health,risk}] }`.
  - With no row it returns `{ asOf: null }`; the tab shows "Not calculated yet".
  - `money` and the `c1`/`c0`/`replacementCost` facts are left out without `WorkOrdersView`.
- `GET /api/asset-health/map?siteId&categoryId` → `{ asOf, cells[{consequence, likelihood, count}] (25), bands{low,medium,high,veryHigh}, notScored }`.
- `GET /api/asset-health/list?...` → `{ total, rows[] }`, ranked by risk descending, health ascending, asset number. Row fields:
  - `assetId`, `assetNumber`, `name`, `siteName`, `categoryName`;
  - `criticality`, `consequence`;
  - `health`, `band`, `likelihood`;
  - `risk`, `riskBand`;
  - `topContributor`, `endOfLife`, `mrr`, `mrrFlag`.
- `GET /api/asset-health/list.xlsx?...` takes the same filters and returns up to 5,000 rows through `TableExport.Xlsx`, with Arabic headers for Arabic users.
- `GET /api/asset-health/trend?days&siteId` → `[{ day, low, medium, high, veryHigh, averageHealth }]`.
- `GET /api/asset-health/quality?queue&page` → `{ counts{noInstallDate,noExpectedLife,notAssessed,missingSpecifications,belowWhatStops}, rows[{assetId,assetNumber,name,siteName}] }`.
- Messages: unknown queue → 400 "Choose a queue from the list." (with Arabic).

- [ ] **Step 1: Write the failing tests** (two sites, one site-limited user, about 8 assets with different facts, after a recalculation):
  - `Map_counts_equal_list_counts_per_cell_and_band`.
  - `Points_lost_add_up_to_100_minus_health`.
  - `List_is_ranked_by_risk_then_health`.
  - `Money_is_hidden_without_work_orders_view`.
  - `Site_limited_user_sees_only_their_site` (map, list, trend, quality).
  - `Each_quality_queue_holds_the_right_assets`, including `belowWhatStops`: A (Low) feeds B (Critical) with no backup → A is listed.
  - `Not_calculated_asset_returns_asOf_null`.
  - `Xlsx_has_the_rows`.
  - `Page_size_over_100_is_capped`.
  - `Unknown_queue_is_refused`.
- [ ] **Step 2:** Run `FullyQualifiedName~AssetHealthReadTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class, then `GuardFilterLift|ArabicCoverage`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): asset health page, map, list, trend and queues API (0.37.0)`.

### Task 7: Two reports

**Files:**
- Modify:
  - `Features/ReportEndpoints.cs` (`Catalog`);
  - `Features/Dashboards/ReportRunner.cs` (two cases);
  - `Localization/ar.json`.
- Test: `AssetHealthReportTests.cs`.

**Interfaces (produces):**
- `asset-risk`:
  - Assets category, permission `AssetsView`, parameters `[SiteP]`.
  - Columns: assetNumber, name, site, category, criticality, consequence, health, band, likelihood, risk, riskBand, topContributor.
  - Summary: scored, veryHigh, high, averageHealth.
- `maintenance-replacement`:
  - Assets category, permission `WorkOrdersView`, parameters `[SiteP]`.
  - Columns: assetNumber, name, replacementCost (currency), source, cost12 (currency), ratio (percent), flagged.
  - Rows are those with an MRR, highest first.
- Titles and descriptions are exactly as in spec §7.

- [ ] **Step 1: Write the failing tests:**
  - `Asset_risk_rows_equal_the_list`.
  - `Maintenance_replacement_ratio_and_flag`: replacement 150,000 with 50,000 of cost → 33.3 and flagged at 30.
  - `Both_reports_in_Arabic`: titles and column labels are translated.
  - `Asset_risk_respects_site_limits`.
  - `Report_works_as_a_dashboard_widget`: POST a dashboard with a report widget `asset-risk`, then GET resolves it.
- [ ] **Step 2:** Run `FullyQualifiedName~AssetHealthReportTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class, then `ReportRunnerTests|ReportArabicTests|ArabicCoverage`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): asset risk and maintenance-to-replacement reports (0.37.0)`.

### Task 8: Web: the asset Health tab

**Files:**
- Create:
  - `web/src/pages/assets/AssetHealth.tsx`;
  - `web/src/pages/assets/health.ts` (pure helpers);
  - `web/src/pages/assets/health.test.ts`.
- Modify:
  - `AssetDetailPage.tsx` (a "health" tab after "costs");
  - `web/src/api/types.ts`;
  - `web/src/locales/en.json` and `ar.json`.

**Interfaces:**
- Consumes the Task 4, 5 and 6 endpoints.
- Produces these helpers in `health.ts`:
  - `bandTone(band) → Mantine colour`: good green, fair lime, poor yellow, veryPoor orange, failing red;
  - `riskTone(riskBand)`: low green, medium yellow, high orange, veryHigh red;
  - `factsText(key, facts, t) → string` (for example "4 breakdowns in 12 months, rising");
  - `CONTRIBUTOR_KEYS`, in the spec's order.

- [ ] **Step 1: Write the failing tests:**
  - `health.test.ts`: tones for every band; `factsText` for all eight keys in English and Arabic, where the Arabic uses Arabic words and Western digits as elsewhere.
  - A `renderHtml` smoke test of `AssetHealth` with a fixture response: the contributors rows are ordered by points lost, and "Not calculated yet" shows when `asOf` is null.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web health`. Expected: FAIL.
- [ ] **Step 3:** Implement the tab per spec §9. It shows:
  - the score, band, as-of date and risk;
  - the contributors table with points-lost bars;
  - a 12-month line (follow the KPI trend widget's chart);
  - the assessment form with help text per axis, and Save/Clear;
  - the health inputs;
  - relationships with an add-link modal (asset picker, kind, note) and remove;
  - "What stops if this fails";
  - "Calculate now" (`AssetsEdit`) when `asOf` is null.
  - Edit controls are hidden without `AssetsEdit`, and the tab works right to left.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web health`, then `WT=$WT $H/cmx-web locales`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): asset health tab (0.37.0)`.

### Task 9: Web: Asset health page, settings, bulk assess, read-only level

**Files:**
- Create:
  - `web/src/pages/assets/AssetHealthPage.tsx` (tabs: Heat map, Ranked list, Trend, Data quality);
  - `web/src/pages/assets/heatmap.ts` and `heatmap.test.ts`;
  - `web/src/pages/settings/HealthSettings.tsx` and `healthSettings.test.ts`.
- Modify:
  - the router and the Assets menu (`/assets/health`, `AssetsView`);
  - `SettingsPage.tsx` (an "Asset health" entry, `SettingsManage`);
  - `AssetsPage.tsx` (a bulk action "Assess criticality");
  - `AssetFormPage.tsx` (a read-only level with "Set by the criticality assessment" when assessed; the asset GET must expose `assessed`, so add it to the detail JSON if missing);
  - the locales.

**Interfaces:**
- Produces `heatmap.ts`:
  - `gridOf(map) → number[5][5]`, rows likelihood 5→1 from top, columns consequence 1→5;
  - `cellRiskBand(c, l)`.
- Produces `healthSettings.ts`:
  - `validateWeights(w) → string | null`;
  - `defaultMatrix()`, matching the server default.

- [ ] **Step 1: Write the failing tests:**
  - `gridOf` places counts correctly.
  - `cellRiskBand(5, 5) == "veryHigh"` and `cellRiskBand(1, 4) == "low"`.
  - `validateWeights` refuses all zeros and 11.
  - `defaultMatrix()` equals the server default for all 25 cells.
  - A `renderHtml` smoke test of the heat map with a fixture.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web heatmap healthSettings`. Expected: FAIL.
- [ ] **Step 3:** Implement per spec §9:
  - clicking a heat-map cell opens the Ranked list filtered to that consequence and likelihood;
  - the list has filters, paging and an Excel download;
  - the trend shows stacked bands plus an average line;
  - the queues link to the asset;
  - settings has weights 0–10 with a line each, the matrix editor with "Reset to default", the MRR threshold, Save (showing the `relevelled` and `recalculated` results) and "Recalculate now".
- [ ] **Step 4:** Run the two filters, then `locales`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(health): asset health page, settings and bulk assessment (0.37.0)`.

### Task 10: Sample data, docs and changelog

**Files:**
- Modify: `server/FourC.Cmms.Core/Services/SampleData.cs`.
- Create: `docs/ASSET_HEALTH.md`.
- Modify: `CHANGELOG.md` (`## [0.37.0] - 2026-12-05`, in the 0.36.0 entry's style: "For administrators", "For everyone who looks after assets"), `docs/API.md` (a short endpoint list).
- Test: an existing sample data test class, if there is one, or `SampleHealthTests.cs`.

- [ ] **Step 1: Write the failing test:** a new sample organization has:
  - expected life on every category;
  - at least 10 assessed assets, whose level equals the default matrix cell;
  - at least one Feeds and one BacksUp link;
  - and after a recalculation, at least 80% of its assets are scored.
- [ ] **Step 2:** Run it. Expected: FAIL.
- [ ] **Step 3:** Seed the data deterministically from the existing random seed. Write `docs/ASSET_HEALTH.md`: how the score works (the contributor table with formulas), weights, the matrix, risk, MRR, the queues and the daily job. Write the CHANGELOG, which must say "Nothing changes for an organization until someone opens it, except a nightly calculation" and name the migration. Add the API.md lines.
- [ ] **Step 4:** Run the test plus `ArabicCoverage`. Expected: PASS.
- [ ] **Step 5:** Commit `docs(health): asset health guide, changelog and sample data (0.37.0)`.
