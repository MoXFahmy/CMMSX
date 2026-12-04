# CMX 0.37.0: Asset health, criticality and risk (design)

Status: DECIDED under the owner's go-ahead of 4 Dec 2026: "Lets follow you proposed sequence, 0.37.0 then 0.38.0 afterwards 0.39.0. keep all conditions in automatic, deploy and release". There is no approval stop. Every call the owner would normally make is listed under "Calls made for the owner" at the end. Branch `feature/asset-health-0.37.0`, cut from main e8cea25 (Release v0.36.0).

## Why

The Maximo parity roadmap card for 0.37.0 brings CMX close to Maximo Health: scoring models, effective age, end of life, and risk. Today CMX gives each asset one hand-set level (Low, Medium, High, Critical) and an optional expected life. It has the raw facts about an asset's condition: breakdowns, downtime, PM work, readings, checklist answers and costs. But nothing turns those facts into "how healthy is this asset and how much risk does it carry".

The card's test of done: **"Each score on Demo Suit data can be traced to its contributors, and the heat map matches the list."** The card's rule: **plain arithmetic, deliberately explainable, no AI.**

## What already exists (and is reused)

- **Criticality.** `enum Criticality { Low=1, Medium=2, High=3, Critical=4 }` (Core/Locations/Locations.cs:44) sits on `Asset` and `Location`, defaulting to Medium.
  - About 40 places use it: asset input, bulk set, filters, sort, import/export sheets, the legacy importer, the BI feed, the admin dashboard, list labels (`ListLabels["criticality"]`), the phone app, sample data and web badges.
  - Many tests post "Medium"/"High". The level, its JSON name and `AssetInput.Criticality` stay exactly as they are.
- **Asset facts.** `CommissionedOn` (install date), `ExpectedLifeYears` (per asset), `PurchasePrice`, `CurrentValue`, `SalvageValue`, `RunsHoursPerDay`, `RunsOn`, `ParentAssetId`, `Status`.
  - Spare units are assets with a `PartId`; `AssetEndpoints.NotSpareUnit` excludes them.
  - `AssetCategory` has only `DowntimeCostPerHour`: it has no expected life and no replacement cost.
  - `AssetInput` is a positional record: new fields must go last with defaults, because import, bulk, duplicate and the phone never send them.
- **Breakdowns and downtime.**
  - `ReportEndpoints.IsFailure(w)` is `Type == Breakdown || AssetWasDown`.
  - `MeasureAsset` and `ReliabilityAsync` (ReportEndpoints.cs:372–379) use `DowntimeMath.Measure` over running days to give planned hours, down hours, availability, MTBF and MTTR.
- **PM.**
  - `PmOutcome(due, completed, status, today)` returns skipped, onTime, late, missed or pending (ReportEndpoints.cs:266).
  - PM work orders carry `PmScheduleId` and `PmDueDate`. Round PMs list their assets in `WorkOrderAsset`.
- **Readings.** `MeasurementReading` has `AssetId`, `PointId`, `Value`, `ReadAt` and a `Level` (Normal, AlertHigh, AlarmHigh, AlertLow, AlarmLow).
- **Checklist answers.** `WorkOrderTask.Answer` is Ok, NotOk or NotApplicable. `AssetId` is set on round steps.
- **Costs.** `CostLinesAsync` (ReportEndpoints.cs:716) gives labour, parts, other and contractor cost per work order per month. `GET /assets/{id}/costs` sums them per year for an asset.
- **Specifications.** `CustomFieldDefinition.IsSpecification` with `CategoryIds`; the values live in `Asset.CustomFields[key]`.
- **Background work.**
  - `PlatformJobs.RunDailyAsync` runs once per UTC date. The marker is held in memory, so a job must be idempotent.
  - `AbcService.RunMonthlyAsync` is the per-tenant pattern: writable tenants, `FixedTenantContext(id, source:"Job")`, `.AllSites()`, the organization's today, and a try/catch per tenant.
  - `UsageDay` is the snapshot-table precedent.
- **Reports.** A `ReportEndpoints.Catalog` entry plus a `ReportRunner` case makes a report that also works as a dashboard widget, saved report, scheduled e-mail and BI feed item, with no further work.
- **Settings.** `TenantSettings` is JSON on `Tenant.Settings`. Its own-page pattern is `PUT /api/settings/lists` with `SettingsDiff.Changes(before, copy, keep: …)`.
- **Guards a new table must pass.**
  - `AuditScope` (recorded or excluded).
  - `ApplySiteFilters` (a site-owned child filters through `Assets.Any(a => a.Id == x.AssetId)`).
  - `GuardFilterLiftTests` (no `AllSites()` statement that also uses a visibility helper or a second set).
  - `ArabicCoverageTests`.
  - `NameColumnTests`.
  - Organization export and erase find TenantId tables on their own. Every migration needs a Designer file.

## Goals

1. **Criticality assessment.**
   - Rate each asset's consequence of failure on four axes (safety, production, cost, environment) and its likelihood of failure, each from 1 to 5.
   - An organization-editable 5 × 5 **criticality matrix** turns consequence × likelihood into the level.
   - Existing levels carry on unchanged until an asset is assessed.
2. **Health score** from 0 to 100 for every asset, built from eight contributors with weights the organization chooses. The asset page shows each contributor's facts, score, weight and the points it took off.
3. **Effective age and expected end of life**, with expected life per category (an asset's own value wins).
4. **Risk** = consequence × likelihood of failure from health, shown as:
   - a 5 × 5 heat map;
   - a ranked list;
   - a trend.
5. **Daily snapshot**, so health and risk have history.
6. **Asset relationships** (feeds, drives, backs up), and "what stops if this fails".
7. **Maintenance-to-replacement ratio** per asset.
8. **Data-quality queues**:
   - no install date;
   - no expected life;
   - not assessed;
   - missing specifications;
   - consequence lower than what stops.
9. Two new reports: **Asset risk ranking** and **Maintenance to replacement ratio**. Both work as widgets and scheduled e-mails.

**Non-goals:**
- No AI narrative (Condition Insight is 0.49.0).
- No sensor feeds (0.48.0).
- No phone changes.
- No import columns for assessments or links (a 0.37.x candidate).
- No KPI-trend entry for average health.
- No BI feed dataset.
- No automatic raising of criticality from relationships: CMX shows and suggests, it does not change.

**Anti-goals:**
- A score nobody can explain.
- A daily job that writes to the `Asset` row. That would bump RowVersion, conflict with people editing the asset, and flood the history log.
- Any change for an organization that never opens the feature, beyond the health tab appearing.

## Approaches

1. **Live computation on every page view.** Always current, but the ranked list and heat map would have to score every asset on every request (MEG has about 290k work orders), and there would be no history. Rejected.
2. **Daily snapshot tables plus a live trace on the asset page.** Fast lists and history, but the asset page could disagree with the list during the day. Rejected because the done test asks the trace and the list to agree.
3. **Daily snapshot that stores the full trace (chosen).** One current row per asset holds the score, every contributor's sub-score, the weights used, and the facts behind each. A lean history row per asset per day holds the trend. The list, heat map, asset page and reports all read the same current row, so they always agree. "Recalculate now" refreshes it on demand.

For criticality, two ways were weighed:
- Keep the level and add the matrix beside it. **Chosen**: the level stays the field every existing feature reads; an assessment sets it.
- Replace the enum with a score. Rejected: it touches about 40 places and breaks imports, the phone and the API for no gain to the user.

## The design

### Shared scales (exact values)

- **Consequence (1–5)**:
  - 1 Negligible;
  - 2 Minor;
  - 3 Moderate;
  - 4 Major;
  - 5 Severe.
  - Each axis has its own help text in the form:
    - Safety: 1 = no injury … 5 = death or permanent disability.
    - Production: 1 = no effect … 5 = the site stops.
    - Cost: 1 = trivial … 5 = a major loss for the site.
    - Environment: 1 = none … 5 = a major release that must be reported.
  - An asset's **consequence** is the **highest** of its rated axes ("worst credible consequence"). Unrated axes are ignored.
- **Likelihood of failure, rated (1–5)**:
  - 1 Rare (less than once in 10 years);
  - 2 Unlikely (once in 5–10 years);
  - 3 Possible (once in 1–5 years);
  - 4 Likely (about once a year);
  - 5 Almost certain (several times a year).
- **Default criticality matrix**: a cell's level comes from the product p = consequence × likelihood:
  - p ≤ 4 → Low;
  - 5–9 → Medium;
  - 10–14 → High;
  - ≥ 15 → Critical.
  - The organization can set any cell to any of the four levels.
- **Health bands and likelihood from health**:

  | Health | Band | Likelihood |
  |---|---|---|
  | 80–100 | Good | 1 |
  | 60–79 | Fair | 2 |
  | 40–59 | Poor | 3 |
  | 20–39 | Very poor | 4 |
  | 0–19 | Failing | 5 |

- **Consequence for an asset that is not assessed** comes from its level:
  - Low → 2;
  - Medium → 3;
  - High → 4;
  - Critical → 5.
- **Risk score** = consequence × likelihood from health (1–25). The bands use the same cut points as the default matrix:
  - ≤ 4 Low;
  - 5–9 Medium;
  - 10–14 High;
  - ≥ 15 Very high.
  - An asset with no health score has no risk. It is counted as "not scored", not placed on the map.
- **Which assets are scored**: every asset except Disposed ones and spare units (`NotSpareUnit`).

### 1. Criticality assessment

- **Columns on `Asset`** (all nullable tinyint, 1–5):
  - `SafetyConsequence`;
  - `ProductionConsequence`;
  - `CostConsequence`;
  - `EnvironmentConsequence`;
  - `FailureLikelihood`.
- **Assessed** means `FailureLikelihood` and at least one consequence are set. When an asset is assessed, `Asset.Criticality` = matrix[consequence, likelihood]. It is saved on the asset, so every existing screen, filter, report, import and the phone show it, and the history log records the change.
- **Endpoints** (permission `AssetsEdit`):
  - `PUT /api/assets/{id}/criticality` with `{ safety, production, cost, environment, likelihood }`. Each is null or 1–5; anything else is refused with "Choose a rating from 1 to 5." Clearing every value removes the assessment and keeps the current level as a hand-set level. The response returns the derived level.
  - `POST /api/assets/criticality/bulk` with `{ ids (1–500), safety, production, cost, environment, likelihood }` applies the same ratings to every asset the person can see, and returns `{ updated }`.
- **Hand-set level on an assessed asset.**
  - The asset form shows the level read-only with "Set by the criticality assessment" and a link to the Health tab.
  - The asset save path, the bulk "set criticality" and the import keep the derived level for assessed assets and ignore a level that is sent.
  - Bulk returns `{ updated, keptAssessed }` so the screen can say "N assessed assets kept their level".
- **Matrix change.** When the organization saves a changed matrix, every assessed asset's level is re-derived through tracked updates (so the history log shows each change), saved in batches of 500. The settings save returns `{ relevelled: n }`.
  - The re-levelling runs in a full-organization context, `FixedTenantContext(tenantId, userId, userName, source: "Settings")`. That gives no site limit and no `AllSites()` statement, and the history log still names the person.
- **Consequence of any asset**, wherever it is shown (health, stops list, queues), comes from one pure function, `Consequence.Of(asset)`. For an assessed asset it is the highest rated axis; otherwise it comes from the level mapping above. It is always computed from the asset itself, never read from the snapshot.

### 2. Expected life, effective age, replacement cost

- **New fields:**
  - `AssetCategory.ExpectedLifeYears` (decimal?, 0.5–100), shown on the category form.
  - `Asset.ReplacementCost` (decimal?, ≥ 0).
  - `Asset.AgeAdjustYears` (decimal?, −50 to +50: "years to add or take off", for example −3 after an overhaul or +2 for harsh duty).
  - The two asset fields are edited on the Health tab through `PUT /api/assets/{id}/health-inputs { replacementCost, ageAdjustYears }` (`AssetsEdit`), not through `AssetInput`.
  - This endpoint and the criticality endpoints take no `RowVersion`: last write wins on these few fields. Their changes go through tracked `SaveChanges`, so the history log records them as for any asset edit.
- **Calculations:**
  - **Expected life** = `Asset.ExpectedLifeYears` if set, else the category's.
  - **Effective age** (years, 1 decimal) = (organization today − `CommissionedOn`) in years + `AgeAdjustYears`, floored at 0.
  - **Expected end of life** (date) = organization today + (expected life − effective age) years. It can be in the past.
  - Any of these is null when the install date or the expected life is missing.

### 3. Health score

**Window.** Every contributor looks at the 365 days up to the organization's today, unless stated.

**The eight contributors.** Each gives a sub-score `s` from 0 to 100 (100 = good) and its facts. "No data" leaves the contributor out.

| Key | Facts | Sub-score | No data when |
|---|---|---|---|
| `age` | effective age, expected life | r = age/life: r ≤ 0.5 → 100; 0.5 < r ≤ 1 → 100 − 120(r − 0.5); 1 < r ≤ 1.5 → 40 − 80(r − 1); r > 1.5 → 0 | no install date or no expected life |
| `pm` | PM WOs counted (onTime + late + missed by `PmOutcome`, due in the window), on time, overdue now (PM WOs due before today and not Completed/Closed/Cancelled) | base = 100 × onTime/counted (100 when counted = 0); s = clamp(base − 20 × overdueNow, 0, 100) | counted = 0 and overdueNow = 0 |
| `breakdowns` | n = failures (`IsFailure`) in 365 days; a = last 182 days; b = the 182 before | s = clamp(100 − 15n − (a > b ? 10 : 0), 0, 100) | never (0 failures = 100) |
| `readings` | latest reading per measurement point on the asset in the window: alarms (AlarmHigh/AlarmLow), alerts (AlertHigh/AlertLow), points | s = clamp(100 − 40 × alarms − 20 × alerts, 0, 100) | no reading in the window |
| `backlog` | open corrective work: Type Corrective or Breakdown, status Open/InProgress/OnHold; old = created more than 30 days ago | s = clamp(100 − 15 × open − 10 × old, 0, 100) | never |
| `downtime` | planned hours, down hours from `DowntimeMath.Measure` exactly as the reliability report measures the asset; A = 100 × (planned − down)/planned | s = clamp(100 − 10 × (100 − A), 0, 100) | planned = 0 |
| `cost` | c1 = maintenance cost (labour + parts + other + contractor, as the asset costs tab) in the last 365 days; c0 = the 365 before | r = c1/c0; s = clamp(100 − 50(r − 1), 0, 100) (so r ≤ 1 → 100) | c0 = 0 |
| `steps` | Ok and NotOk answers on the asset's checklist steps (a step's own `AssetId`, else its work order's) on work orders completed in the window | share = notOk/(ok + notOk); s = clamp(100 − 200 × share, 0, 100) | ok + notOk = 0 |

**Which work orders count for an asset.** A work order counts when its `AssetId` is the asset, or the asset is on its round (`WorkOrderAsset`), for `pm`, `breakdowns` and `backlog`. Costs count only on the work order's own `AssetId`, as the asset costs tab does.

**Weights.**
- Integers 0–10 per contributor, held in the organization's settings.
- Defaults:

  | Contributor | Weight |
  |---|---|
  | age | 3 |
  | pm | 2 |
  | breakdowns | 3 |
  | readings | 2 |
  | backlog | 1 |
  | downtime | 2 |
  | cost | 1 |
  | steps | 1 |

- Weight 0 turns a contributor off. All zeros is refused with "Give at least one contributor a weight."

**Health** = round(Σ wᵢsᵢ / Σ wᵢ) over contributors with data and wᵢ > 0. It is null ("Not enough data") when there are none.
- **Points lost** by each contributor = wᵢ / Σw × (100 − sᵢ), shown to one decimal. They add up to 100 − health, before rounding. The asset page lists the contributors with the most points lost first: these are the ones that "pulled the score down".

**Maintenance-to-replacement ratio (MRR)** = c1 / replacement cost × 100.
- Replacement cost = `Asset.ReplacementCost`, else `PurchasePrice`. The page says "purchase price used" when it falls back.
- MRR is null when neither exists or the value is 0.
- An asset is flagged when MRR ≥ `MrrFlagPercent` (setting, default 30, range 1–500).

### 4. Snapshots and the daily job

**Tables.** Both are `Entity + ITenantOwned`, listed in `AuditScope.Excluded`, and site-filtered through `Assets.Any(a => a.Id == x.AssetId)`. Each has an FK to `Asset` like `DowntimeEvent`, and is page-compressed.

- **`AssetHealth`**: the current trace, one row per asset (unique TenantId + AssetId). Columns:
  - `Day` (DateOnly, organization day) and `CalculatedAt`;
  - `Health` and `Likelihood` (tinyint?);
  - `Consequence` (tinyint);
  - `Risk` (tinyint?);
  - `Criticality` (int, the level at the time);
  - eight sub-scores `AgeScore … StepsScore` (tinyint?, null = no data);
  - `Weights` (nvarchar(40), "3,2,3,2,1,2,1,1", the weights used);
  - `Facts` (nvarchar(max) JSON: per contributor the facts in the table above, plus `effectiveAge`, `expectedLife`, `endOfLife`, `mrr`, `replacementCost`, `replacementSource`, `c1`);
  - `Mrr` (decimal(9,1)?).
- **`AssetHealthDay`**: history, one row per asset per day (unique TenantId + AssetId + Day). Columns:
  - `Day`;
  - `Health`, `Likelihood` and `Risk` (tinyint?);
  - `Consequence` (tinyint).
  - Rows older than 1,100 days are deleted by the job.

**`AssetHealthService.CalculateAsync(tenantId, today, ct)`** scores every scored asset of one organization.
- It runs under `FixedTenantContext(tenantId, source: "Job")` with `.AllSites()`.
- It uses **set-based queries**, one per contributor, grouped by asset, over the whole organization. It never runs a query per asset. The downtime measure runs in memory from grouped downtime events, using the same running-day rules.
- It replaces the organization's `AssetHealth` rows and today's `AssetHealthDay` rows: it deletes, then inserts in batches of 1,000. Running it twice on the same day gives the same rows.

**Daily job.**
- `PlatformJobs.RunDailyAsync` adds the "Calculating asset health" job.
- For each writable tenant whose `AssetHealthDay` has no row for the organization's today, it calls `CalculateAsync`.
- It uses a try/catch per tenant, logging the exception type and tenant id only.

**Asset-set mode.**
- `CalculateAsync(tenantId, today, assetIds?, ct)` takes an optional set of asset ids. Each set-based query then filters to those ids.
- For the given assets it replaces their `AssetHealth` rows and upserts today's `AssetHealthDay` rows. A given asset that is no longer scored (Disposed, deleted, a spare unit) loses its `AssetHealth` row.
- It runs right after each change that moves a score, inside the same request, for just the assets changed:
  - `PUT /assets/{id}/criticality` and the bulk assessment (consequence and risk move);
  - `PUT /assets/{id}/health-inputs` (age and MRR move);
  - `POST /api/assets/{id}/health/refresh` (`AssetsEdit`). The Health tab offers this as "Calculate now" when the asset has no row yet, for example an asset added since the last run.
- Links do not move any score; they only change "what stops" and the `below-what-stops` queue, which are computed live.

**Settings changes.** Saving weights or the matrix re-levels as above and then recalculates the whole organization in the same request. It uses the same full-organization context and the same lock as "Recalculate now". The page shows the result. If MEG shows this is too slow, both move to the background together.

**Which organizations.** The daily job scores every writable organization: health works from day one without anyone switching it on, which is what the done test needs. Nothing changes on screen for an organization that never opens the tab or the page. An organization with no scored assets re-runs a single cheap count each day; that is accepted, and it gets no marker.

**Rows that leave.**
- A full calculation replaces all of the organization's `AssetHealth` rows, so Disposed, deleted and spare-unit assets drop out of the map, the list and the "not scored" count on the next run.
- "Not scored" = `AssetHealth` rows with a null `Health`.
- History rows stay. The `Assets` query filter hides a deleted asset's history.

**Recalculate now.**
- `POST /api/asset-health/recalculate` (`SettingsManage`) runs `CalculateAsync` for the caller's organization in the request.
- A per-tenant lock refuses a second run while one is going ("A recalculation is already running.").
- It returns `{ assets, scored, seconds }`.
- MEG's time is measured in the real-data check. If it takes more than 60 seconds, the fix wave moves it to the background.

### 5. Asset relationships

- **`AssetLink`** (`TenantEntity`, recorded in the history log):
  - `FromAssetId`, `ToAssetId`, `Kind` (Feeds 1, Drives 2, BacksUp 3), `Note` (≤ 200).
  - It is unique on (From, To, Kind) among rows that are not deleted.
  - Its site filter requires both ends to be visible: two `Assets.Any(...)` conditions in `ApplySiteFilters`. That is a model query filter, not an `AllSites()` statement, so `GuardFilterLiftTests` does not apply.
- **Meaning:**
  - "A feeds B" and "A drives B" mean that B stops when A fails.
  - "A backs up B" means A takes over when B fails.
- **Endpoints:**
  - `GET /api/assets/{id}/links` (`AssetsView`) returns:
    - `feeds`, `drives`, `fedBy`, `drivenBy`, `backsUp`, `backedUpBy` (each with id, number and name);
    - `stops`: what stops if this asset fails.
  - `POST /api/assets/{id}/links { toAssetId, kind, note }` (`AssetsEdit`) refuses:
    - a link to itself: "An asset cannot be linked to itself.";
    - a duplicate: "These assets are already linked that way.";
    - a link to an asset the person cannot see: the same not-found as elsewhere;
    - more than 50 links on one asset: "An asset can have up to 50 links."
  - `DELETE /api/asset-links/{id}` (`AssetsEdit`) soft-deletes the link.
- **What stops.**
  - If the asset has at least one backup that is not Disposed, nothing stops ("Backed up by …").
  - Otherwise it is every asset reachable through Feeds and Drives links, breadth first, with a visited set. The walk stops at depth 10 and 200 assets, and lists the stopped assets with their consequence.

### 6. Reading health

- **`GET /api/assets/{id}/health`** (`AssetsView`) returns:
  - the current row: health, band, likelihood, consequence (and whether it comes from an assessment or the level), risk and band;
  - the contributors list (key, facts, sub-score, weight, points lost), sorted by points lost;
  - the assessment ratings and derived level;
  - effective age, expected life, end of life;
  - MRR and its source;
  - `asOf` (the row's Day);
  - `trend`: `AssetHealthDay` rows for 365 days.
  - **Money** (c1, c0, replacement cost) is only returned to people with `WorkOrdersView`, as the asset costs tab requires. Others get the sub-score, the ratio r and the MRR percent.
- **`GET /api/asset-health/map?siteId&categoryId`** (`AssetsView`) returns:
  - 25 cells: consequence 1–5 × likelihood 1–5, each with a count;
  - counts per risk band;
  - `notScored`;
  - `asOf`.
- **`GET /api/asset-health/list?siteId&categoryId&criticality&band&consequence&likelihood&search&page&pageSize`** (`AssetsView`) returns the current rows, ranked:
  - by risk, highest first;
  - then health, lowest first;
  - then asset number.
  - Columns: asset number, name, site, category, level, consequence, health, band, likelihood, risk, risk band, top contributor (most points lost), end of life, MRR, MRR flag.
  - `pageSize` is at most 100.
  - The same filters drive `GET /api/asset-health/list.xlsx`, which exports up to 5,000 rows through `TableExport.Xlsx`.
- **`GET /api/asset-health/trend?days=90&siteId`** (`AssetsView`, days 7–365) returns, per day, the count of assets in each risk band and the average health.
- **`GET /api/asset-health/quality?queue=&page`** (`AssetsView`) returns the five queues with counts and, for the chosen queue, the assets (paged, 100 at a time). Queues, computed live:

  | Queue | Holds |
  |---|---|
  | `no-install-date` | assets with no `CommissionedOn` |
  | `no-expected-life` | assets with no expected life, on the asset or its category |
  | `not-assessed` | assets that have not been assessed |
  | `missing-specifications` | assets whose category has specification fields (`IsSpecification`, `CategoryIds` containing the category or empty if that means all categories; the builder checks which) and at least one value is empty |
  | `below-what-stops` | assets that are not backed up and whose consequence is lower than the highest consequence of what stops |

  All queues skip Disposed assets and spare units.

### 7. Reports

Two `Catalog` entries in the Assets category, each with a `ReportRunner` case, English and Arabic titles and column names:

- **`asset-risk`**, "Asset risk ranking": "Assets ranked by risk, with their health, consequence and the contributor that took off the most points."
  - Permission `AssetsView`; parameters site.
  - Rows come from `AssetHealth`, ranked as the list.
  - Summary: assets scored, Very high, High, average health.
- **`maintenance-replacement`**, "Maintenance to replacement ratio": "Each asset's maintenance cost in the last 12 months against its replacement cost."
  - Permission `WorkOrdersView`; parameters site.
  - Rows with an MRR, highest first.
  - Columns: replacement cost, the source, cost in 12 months, ratio, flag.

### 8. Settings

- **`TenantSettings.Health`** (`HealthSettings`):
  - `Weights` (eight ints, the keys above, defaults above);
  - `Matrix` (25 levels, likelihood-major, defaults above);
  - `MrrFlagPercent` (default 30).
- **Endpoints:**
  - `GET /api/settings/health` (`SettingsManage`; the asset page reads the matrix and weights through its own endpoints, so others never need this).
  - `PUT /api/settings/health` with the `SettingsDiff` keep pattern and a "SettingsChanged" history event. It validates:
    - each weight 0–10, and not all zero;
    - 25 cells, each a level;
    - MRR 1–500.

### 9. Web

- **Asset detail page: a new "Health" tab** after Costs. It shows:
  - the score (large number plus band colour), "as of" date, risk cell and band;
  - the contributors table (name, facts in words, score, weight, points lost) with a bar per points lost;
  - a 12-month health line;
  - **Criticality assessment**: four consequence selects with help text, a likelihood select, the resulting level, and Save/Clear (`AssetsEdit`);
  - **Health inputs**: replacement cost, age adjustment;
  - **Relationships**: three groups, add link (asset picker plus kind plus note), remove;
  - **What stops if this fails**.
  - "Not enough data" shows which inputs are missing, linking to the data-quality meaning.
- **New page `/assets/health` "Asset health"**, under the Assets menu, needing `AssetsView`. It has four tabs:
  - **Heat map**: a 5 × 5 grid, consequence across and likelihood up, coloured by risk band, with counts. Clicking a cell opens the ranked list filtered to that cell.
  - **Ranked list**: filters, paging, Excel.
  - **Trend**: risk bands stacked over 90 days, plus the average-health line.
  - **Data quality**: the five queues with counts and lists that link to the asset.
- **Settings › Asset health** (`SettingsManage`):
  - weights 0–10 per contributor, with one line on what each measures;
  - the matrix editor (25 cells, each a level select, "Reset to default");
  - the MRR threshold;
  - "Recalculate now", showing the result.
- **Category form**: expected life (years).
- **Assets list**: a bulk action, "Assess criticality", that opens the five selects and applies them to the selected assets. The asset form shows the read-only level for assessed assets.
- Everything is in English and Arabic, and the pages work right to left.

### Permissions and migration

- **No new permissions.** View uses `AssetsView`; assess, links and health inputs use `AssetsEdit`; settings and recalculate use `SettingsManage`; money in health uses `WorkOrdersView`.
- **API keys** follow the asset endpoints' existing rules: reads are open, writes are closed where asset writes are closed.
- **One migration, `AssetHealth0370`**, adds:
  - the five rating columns, `ReplacementCost` and `AgeAdjustYears` on `Assets`;
  - `ExpectedLifeYears` on `AssetCategories`;
  - the tables `AssetLinks`, `AssetHealth` and `AssetHealthDays`.
  - Settings need no migration (they are JSON).
- **Sample data** for new sample organizations gets category expected lives, ten assessed assets and a few links (feeds, backs up).

## Real-data check

This runs on a throwaway copy (Cmms036, the MEG and EGA imports), on the 0.37.0 image on port 8082:

1. Run "Recalculate now" for MEG and EGA and record the time and the counts of scored and not-scored assets.
2. Pick three MEG assets with different bands. Each one's points lost must add up to 100 − health, and its facts must match the asset's work orders, readings and costs (spot-check two contributors per asset against the existing reports).
3. The heat-map counts must equal the ranked-list counts per cell and per band.
4. A site-limited user sees only their site in the map, list, queues and reports. The EGA admin sees nothing of MEG.
5. Assess one asset: its level changes and the history log shows it. Change one matrix cell: the assessed assets are re-levelled.
6. Add feeds/backs-up links: "what stops" and the `below-what-stops` queue behave as described.
7. The data-quality counts are plausible against SQL counts.
8. The Arabic health tab and page read right to left (from the API's Arabic labels plus one screen check).
9. Both reports run, and the daily job does not run twice on the same organization day.

## Size

L, about 2.5 days. Ten tasks:
1. model and migration;
2. criticality and settings;
3. links;
4. the pure calculator;
5. the service and job;
6. the read endpoints;
7. reports;
8. the web Health tab;
9. the web Asset health page, settings and the category/bulk changes;
10. sample data and docs.

## Left to the builder

- Exact component structure on the web, chart library use (follow the KPI trend widget), and colours (follow the existing badge tones).
- How the set-based queries are written, as long as there is one per contributor per organization and the results equal the formulas above.
- Whether `CategoryIds` empty means "all categories" for specification fields: follow what the specifications screen already does.

## Calls made for the owner

- Kept the four-level criticality enum and derived it from the matrix, instead of replacing it. This keeps about 40 uses and the phone working. Cost if wrong: a later switch to a numeric criticality.
- Consequence = the highest of the four axes, not a weighted sum: the worst credible consequence is the usual rule and easy to explain. Cost if wrong: a setting later.
- The rated likelihood feeds criticality, and the health-derived likelihood feeds risk. Risk would double-count if both fed it. Cost if wrong: re-thinking the risk axis.
- Assets that are not assessed take their consequence from their level (Low 2, Medium 3, High 4, Critical 5). No ratings are invented for them.
- The exact contributor formulas, default weights, bands and the MRR threshold of 30% are mine. All of them are documented, and the weights and threshold can be changed by the organization.
- Relationships suggest through a data-quality queue rather than raising criticality automatically, so the organization's ratings are never changed behind its back.
- An assessed asset's level cannot be set by hand. The form shows it read-only, and bulk and import keep the derived level. Clearing the assessment brings the hand-set level back.
- History is kept for three years (1,100 days).
- Recalculation runs in the request, with a per-organization lock, unless MEG shows it is too slow.
- No new permissions.
- Builder-check answers:
  - **Scores update at once** for the assets an edit touches (assessment, health inputs, Calculate now). A settings change recalculates the whole organization.
  - **The daily job scores every writable organization**, with no opt-in, so health is there from day one.
  - **Consequence is always computed from the asset itself.**
  - **The link site filter checks both ends.**
  - **No `RowVersion`** on the small health endpoints.
  - **Rows for disposed or deleted assets** leave on the next full calculation.
