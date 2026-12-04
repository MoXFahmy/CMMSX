# CMX 0.38.0: Stock-level optimisation (design)

Status: DECIDED under the owner's go-ahead of 4 Dec 2026: "Lets follow you proposed sequence, 0.37.0 then 0.38.0 afterwards 0.39.0. keep all conditions in automatic, deploy and release". There is no approval stop. Every call the owner would normally make is listed under "Calls made for the owner" at the end. Branch `feature/stock-optimisation-0.38.0`, cut from main 383dbe5 (v0.37.0 plus its due-time fix).

## Why

The Maximo parity roadmap card for 0.38.0 brings CMX close to Maximo's inventory optimisation. Today every store level (minimum, re-order level, maximum, re-order quantity) is typed by hand or imported from the old system. The re-order proposal trusts those numbers. Nothing tells a storekeeper whether a level is too high (cash tied up on shelves) or too low (a breakdown waits for a part).

CMX already has what is needed to work them out: every issue and return in the stock ledger, purchase orders and their receipts, planned lead times in the supplier catalogue, and, since 0.37.0, each asset's criticality and risk.

The card's test of done: **"each recommendation can be traced to its demand, lead time and service level, and applying a batch changes the levels the re-order proposal uses."** The card's rule: **plain, explainable arithmetic; AI only explains, it never sets a number.**

## What already exists (and is reused)

- **Store levels.** `StockLevel` (Core/Inventory/Inventory.cs:69) holds, per part and store: `MinLevel`, `ReorderLevel`, `MaxLevel`, `ReorderQuantity`, `QuantityOnHand`, plus the 0.34.0 ABC and cycle-count fields. Hand edits go through `PUT /parts/{id}` with `LevelInput` and `LevelRules` (InventoryEndpoints.cs ~296–310, ~760). Level changes are audited field by field as a child of the part.
- **Parts.** `Part.AverageCost`, `LastPurchasePrice`, `StandardPrice`, `LeadTimeDays`, `IsCritical`, `IsKit`, `IsActive`, `PreferredSupplierId`.
  - Stock value is `QuantityOnHand × AverageCost`, except serial-tracked parts, which are valued per unit and condition through `SerialUnits.LineValue` (0.34.0). Those are out of this release's value totals.
- **The ledger.** `StockTransaction` with a signed `Quantity`, `Type` (Receipt, Issue, Return, Adjustment, TransferOut/In, KitOut/In), `Date`, `PurchaseOrderId`, `PurchaseOrderLineId`, `SupplierId`.
  - Demand is Issue (negative) net of Return, as the 0.34.0 ABC service counts it (`AbcService.UseAsync`, `AllSites()`).
- **The re-order proposal.** `GET /api/inventory/proposal` (InventoryEndpoints.cs ~553): a level is proposed when `available + on order ≤ ReorderLevel` and `ReorderQuantity > 0`. `SuggestedQuantity` orders `max(ReorderQuantity, MaxLevel − available − on order, planned need)`. Kits are never proposed.
  - **This release changes no proposal rule.** It only recommends better numbers for the four fields.
- **Lead times.**
  - Planned: `SupplierPart.LeadTimeDays` (catalogue) and `Part.LeadTimeDays`.
  - Actual: `PurchaseOrder.OrderDate` against the receipt entries that carry `PurchaseOrderLineId`. A purchase order has no received date of its own.
- **Criticality.** Parts carry only `IsCritical`. Assets carry `Criticality` (Low..Critical), and 0.37.0 adds `AssetHealth` risk. A part reaches assets through `AssetPart` (the asset's spare-parts list).
- **Approvals.**
  - Purchase requests have one approver, and "You can't approve your own request" (PurchaseRequestEndpoints.cs:365).
  - Approval levels cover purchase orders only. There is no general approval engine.
  - `GET /approvals/mine` lists requests and orders.
- **AI.** `AiService.RunAsync(AiFeature, …)` with a JSON schema, the monthly allowance and the `AiCall` log. `AiFeature { Report, Diagnosis, Translation, Nameplate }`. `AiCall` links only a work order or request.
- **Reports.** `ReportEndpoints.Catalog` plus `ReportRunner`.
  - Existing: stock-valuation, stock-reorder, parts-consumption, dormant-stock (days default 180).
  - Labels go through `Translator.T` and names through `Bilingual.Pick` (or inline `Bilingual.Arabic` checks inside queries); the row cap is 5,000 with a notice.
- **Background work.** `PlatformJobs` plus `RunServiceJobAsync`. The per-organization pattern is `AssetHealthService.RunDailyAsync`: fixed tenant context, one-at-a-time gate, per-organization try/catch, and the 0.37.0 waits of 60 s daily, 15 s save and 30 s refresh.
- **Settings.** `TenantSettings` blocks such as `Inventory` and `Health`, with their own endpoint (`/settings/health`), a `SettingsDiff` and an `AuditLog.Event`. The general `PUT /settings` must keep the block it does not edit.
- **Bulk.** `Bulk.MaxRows` = 500. `POST /api/assets/bulk` is the precedent.
- **Nothing exists** for safety stock, service level, EOQ, slow-moving, obsolete or critical-spare logic.

## Goals

1. **A recommendation per store level** for every active part in an active store, except kits and serial-tracked parts (see "Scope" under §2): minimum, re-order level, maximum and re-order quantity. Each comes from:
   - demand history (12 months by default);
   - lead time and how much it varies (actual where there are at least 3 deliveries, planned otherwise);
   - a service level set by the part's criticality.
2. **Every number explained** in plain words on the screen: "used 14 a month… lead time 21 days from 5 deliveries… service level 97.5% because it is a spare for PUMP-01 (High)…".
3. **Before and after** over any filter (site, store, class, kind):
   - average stock value, now vs recommended;
   - expected stock-outs a year, now vs recommended;
   - the stock value above the recommended maximum (excess).
4. **Apply in bulk with approval.**
   - Selected recommendations become a **stock level change**, which someone else approves. Approving applies it.
   - An organization can switch approval off, so a one-person team applies directly.
   - A line whose level was edited since it was proposed is skipped, not overwritten.
5. **Slow-moving and obsolete stock** with its value and actions:
   - stop re-ordering (through the same change);
   - move it to a store that uses it (the existing transfer);
   - write it off (the existing adjustment).
6. **A critical-spares check:** each critical spare against the stock held on the asset's site. Status is OK, Below minimum or None held, with the assets it protects.
7. **A short AI explanation** per recommendation, on request, only where the organization has AI on. It is cached on the recommendation until the numbers change.
8. **Two reports:** "Stock level recommendations" and "Critical spares".
9. **The 0.37.0 carry-over fix (R28):**
   - `HealthMath.EndOfLife` returns null when the expected life is 0 or less.
   - The "no expected life" data-quality queue treats 0 as missing.

**Non-goals:**
- Changing the re-order proposal's rules.
- Multi-echelon optimisation across stores (each store level is computed on its own).
- Forecasting trends or seasonality (a flat average with its variation).
- Supplier selection.
- Phone app changes.

**Anti-goals:**
- AI setting or changing a number.
- Silently overwriting a level someone edited.
- Recommending zero stock for a critical spare.
- A daily run that writes to `StockLevel` (only an approved change writes levels).

## Approaches

1. **Calculate on demand when the page opens.** Nothing is stored. Simple, but the numbers can change between proposing and approving. The before/after totals over 24,000 MEG levels would be recomputed on every visit. The AI explanation would have nothing stable to attach to.
2. **A nightly calculation into a recommendations table, plus a change batch with approval (chosen).** This is the same shape as 0.37.0 health: a daily job, "Recalculate now", stable numbers to filter, total and explain. Proposing copies the numbers into the change, so the approver sees exactly what will be written.
3. **Write the levels directly every night.** It needs no approval, but it breaks the card's "with approval" and the anti-goal.

## The design

### Exact values

- **Service levels by class** (settings; choices 90, 95, 97.5, 98, 99, 99.5 %):
  - Critical 99;
  - High 97.5;
  - Medium 95;
  - Low 90.
- **z for each choice** (fixed table, no computation):

  | Service level | z |
  |---|---|
  | 90 | 1.2816 |
  | 95 | 1.6449 |
  | 97.5 | 1.9600 |
  | 98 | 2.0537 |
  | 99 | 2.3263 |
  | 99.5 | 2.5758 |
- **Φ(k)** (the share of cycles with no stock-out) uses Abramowitz & Stegun 7.1.26 through erf, rounded to 4 places. Tests pin:
  - Φ(0) = 0.5000;
  - Φ(1.6449) = 0.9500;
  - Φ(2.3263) = 0.9900;
  - Φ(−1) = 0.1587.
- **Settings defaults** (`TenantSettings.Stock`, a new `StockSettings`):

  | Setting | Default | Allowed |
  |---|---|---|
  | HistoryMonths | 12 | 6–36 |
  | MinHistoryMonths | 3 | fixed |
  | DefaultLeadTimeDays | 30 | 1–365 |
  | LeadTimeSamplesNeeded | 3 | fixed |
  | OrderCoverDays | 90 | 7–365 |
  | OrderingCost | null (EOQ off) | |
  | HoldingRatePercent | 20 | 1–100 |
  | SlowMovingDays | 180 | 30–730, and at most HistoryMonths × 30 |
  | ObsoleteDays | 730 | must exceed SlowMovingDays; up to 1,825 |
  | CriticalSpareMinimum | 1 | 1–100 |
  | UnlinkedClass | Medium | |
  | NeedsApproval | true | |
- **Month length** for σd: 30.4375 days. Daily rates use the real length of the counted months.

### 1. The part's class, critical spares and covered sites

Per part (organization-wide):
- **The class** is Critical when `Part.IsCritical`. Otherwise it is the highest `Criticality` of the active, non-disposed assets that list the part in their spare-parts list (`AssetPart`). With no such asset, it is `UnlinkedClass`.
- **A critical spare** is a part with `IsCritical`, or one listed on an asset whose level is Critical, or whose 0.37.0 risk band is Very high.
- **Covered sites** (where a critical spare must be held):
  - the sites of the protected assets (Critical level or Very high risk) that list it;
  - for a part that is critical by its flag alone (no such asset), every site where it has a store level. The 4CSQL import sets `IsCritical` but fills no spare-parts lists, so on MEG and EGA this is the common case.
- **A covered level** is a store level of a critical spare in a store on one of its covered sites. Only covered levels get the insurance rule (§4.3). A critical spare's levels on other sites follow the normal rules with the Critical service level.
- **The facts keep the reason:** the rule, and the protected asset numbers (up to 5, plus a count).

### 2. Demand

**Scope.**
- **Included:** active parts in active stores, shelf-life parts included.
- **Left out:**
  - **Kits** (assembled, never bought).
  - **Serial-tracked parts.** These are rotables valued unit by unit: a repaired unit coming back cancels its issue, so demand arithmetic does not fit. They still appear in the critical-spares check (§9) with their count on hand. They are left out of recommendations, the slow list and the value totals.

**Window.** The `HistoryMonths` whole calendar months before the current month, in the organization's local dates. In December 2026 with 12 months, the window is December 2025 to November 2026. The current partial month is never counted.

**Use** (outward movement from the store) is −(Issue + Return + TransferOut + KitOut), with signed ledger quantities, using `AllSites()`.
- Issues and transfers out are negative, and returns are positive, so returns reduce use.
- A store that feeds others by transfer has their transfers as its use; the 4CSQL import turns transfer issues into TransferOut.
- A component used in kit assembly has the KitOut as use.
- Receipts, adjustments, TransferIn and KitIn are not use.

**History start.** The date of the level's first ledger movement of any type in that store. A level that has never moved has no history (Kind New, §4).

**Counted months.** The window months that begin on or after the history start's month. The month containing the history start counts only if the history starts on its first day. Demand in months that are not counted is ignored.

**Rates:**
- D = use in counted months;
- d = max(D, 0) ÷ the counted months' total days (daily rate), and 0 when no month is counted. Returns in the window can exceed issues (pre-flight F2);
- σm = population standard deviation of the counted monthly totals;
- σd = σm ÷ √30.4375.

**Flags:**
- **Sporadic:** use fell in fewer than 3 counted months.
- **Not enough history:** fewer than `MinHistoryMonths` (3) counted months.

**Last use.** The latest Issue, TransferOut or KitOut in that store, over all history including the current month. It drives slow-moving and obsolete (§5).

### 3. Lead time

Per part (organization-wide, because suppliers deliver by part):
- **Samples:** for each purchase-order line received in the last 24 months, take the date of its first receipt entry minus the order's `OrderDate`, in days. Keep samples from 0 to 365.
- **Actual:** with at least `LeadTimeSamplesNeeded` samples, L = their mean and σL = their population standard deviation. The source is "Actual, N deliveries".
- **Planned:** otherwise, L comes from the first of these that is set:
  - the preferred supplier's catalogue `LeadTimeDays`;
  - `Part.LeadTimeDays`;
  - `DefaultLeadTimeDays`.

  σL = 0, and the source says which one was used.
- **Feeder stores:** a store fed by transfer still uses the supplier lead time. This is the non-goal of multi-store optimisation, and the guide says so.

### 4. The recommendation

Let z come from the class's service level and c be the unit cost: `AverageCost`, or else `LastPurchasePrice`, or else `StandardPrice`. A quantity is "rounded up" to whole units (`Math.Ceiling`).

**Kinds.** Exactly one per level, decided in this order:

| Kind | When | Numbers |
|---|---|---|
| CriticalInsurance | covered level with d = 0, or with not enough history, or never moved | §4.3 |
| New | never moved, or never used and its history start is less than `SlowMovingDays` ago | none (too soon) |
| NotEnoughHistory | d > 0 but fewer than 3 counted months | none |
| Regular / Sporadic | d > 0 and at least 3 counted months (Sporadic when the flag is set) | §4.1; a covered level also gets §4.3's floor |
| SlowMoving | d = 0, on hand > 0, last use (or history start if never used) at least `SlowMovingDays` and less than `ObsoleteDays` ago | stop re-ordering (all four 0) |
| Obsolete | d = 0, on hand > 0, at least `ObsoleteDays` ago | stop re-ordering |
| NoUse | d = 0 and nothing on hand, at least `SlowMovingDays` ago | stop re-ordering |

**d** is max(D, 0) ÷ the counted days, and 0 when no month is counted (§2).

**Every level gets exactly one Kind** (pre-flight F2):
- With `SlowMovingDays` at most HistoryMonths × 30, use before the window is always at least `SlowMovingDays` ago.
- A never-used level is New or slow by its history start.
- **The gap:** a level that is not covered, has d = 0, and was used less than `SlowMovingDays` ago matches no row. That happens with use only in the current month (last use counts the current month), or only in the uncounted month of the history start.
- **The rule:** a level that no row matches is New: no numbers, too soon.

**New** protects recently bought stock from being recommended down to zero.

**4.1 Regular (d > 0):**
- σLT = √(L × σd² + d² × σL²);
- SS = z × σLT;
- ROP = d × L + SS.
- **Order quantity Q:**
  - With `OrderingCost` set and c > 0: EOQ = √(2 × D₃₆₅ × S ÷ (H × c)), where D₃₆₅ = d × 365, S = OrderingCost and H = HoldingRatePercent ÷ 100.
  - Otherwise: Q = d × OrderCoverDays.
  - Then Q ≥ 1, rounded up to the preferred supplier's pack: `PackSize × max(MinPacks, packs)` when the catalogue row exists.
- **Recommended:**
  - Minimum = ⌈SS⌉;
  - Re-order level = ⌈ROP⌉;
  - Re-order quantity = ⌈Q⌉;
  - Maximum = Re-order level + Re-order quantity.

**4.2 Stop re-ordering** (SlowMoving, Obsolete, NoUse): Minimum, re-order level, maximum and re-order quantity are all 0. The existing proposal skips a level with re-order quantity 0. These kinds never apply to a covered level.

**4.3 Critical spare insurance levels** (CriticalInsurance), where n = `CriticalSpareMinimum`:
- Minimum = n;
- Re-order level = n − 1;
- Re-order quantity = 1;
- Maximum = n.

This orders one as soon as stock falls below n, and the existing proposal rule (`position ≤ re-order level`) makes that work.

**A covered level with d > 0** uses 4.1, but its Minimum is at least n, and its Re-order level at least n − 1.

Inactive parts, kits and serial-tracked parts get no row.

### 5. Slow-moving and obsolete

- **The slow list** holds the levels whose Kind is SlowMoving or Obsolete, plus levels of any non-covered Kind with on hand > 0 whose last use is at least `SlowMovingDays` ago. A Regular level can still have used stock 7 months ago.
  - Covered levels of critical spares are never on it: their stock is insurance and is shown in the critical-spares check instead.
  - Serial-tracked parts are not on it.
- **Value at risk:** on hand × c.
- **Excess:** for any level with numbers, max(on hand − recommended maximum, 0) × c.
- **Where it is used:** other stores (on any site) where the part had use in the window. These are offered as "Move to" targets.
- **Actions on a line:**
  - **"Propose its recommendation"** goes into a stock level change (§8). For SlowMoving and Obsolete that means stop re-ordering. For a Regular level it is its recommended levels. There are no hand-typed target values.
  - **"Move"** opens the existing transfer dialog, prefilled.
  - **"Write off"** opens the existing adjustment dialog, prefilled. It needs `inventory.transact`, as today.

### 6. Before and after (per level, summed over the view)

- **Now:**
  - Q₀ = max(ReorderQuantity, MaxLevel − ReorderLevel) when ReorderQuantity > 0. Otherwise the level is not re-ordered.
  - SS₀ = ReorderLevel − d × L.
- **Average stock value:**
  - when re-ordered: (max(SS, 0) + Q ÷ 2) × c;
  - when not re-ordered: on hand × c.
- **Expected stock-outs a year** (d > 0 only):
  - (d × 365 ÷ Q) × (1 − Φ(SS ÷ σLT));
  - with σLT = 0, the second factor is 0 when SS ≥ 0, else 1;
  - "not re-ordered" with d > 0 counts as d × 365 ÷ max(on hand, 1) stock-outs, capped at 12 a year.
- The same formulas give the "after" figures from the recommendation.
- Totals are sums, rounded to 2 places for money and 1 for stock-outs.

### 7. Storage and the daily job

- **`StockRecommendation`**, one per StockLevel, with a unique `StockLevelId`. It holds:
  - `TenantId`, `PartId`, `StoreId`;
  - `CalculatedOn` (local date) and `Kind`;
  - `Class` and `ServiceLevel`;
  - d, σd, L, σL, `LeadTimeSource`, `LeadTimeSamples`;
  - the four recommended values (null for New and NotEnoughHistory);
  - before and after value and stock-outs, and excess value;
  - `LastUseOn`, `HistoryStart`, `IsCriticalSpare` and `IsCovered`;
  - a `Facts` JSON (asset numbers, months counted, pack used, EOQ or cover);
  - `AiText`, `AiLanguage`, `AiAt`.
- **The AI cache** is cleared whenever any recommended value, kind or service level changes on recalculation.
- **`StockOptimisationService`** follows `AssetHealthService` exactly:
  - `RecalculateOrgAsync` (upsert, delete rows whose level is gone);
  - **Foreign keys** (pre-flight F8): store deletion, part edits and part deletion hard-delete store levels.
    - `StockRecommendation` goes with its level: a cascade foreign key, or none. Never `Restrict`.
    - `StockLevelChangeLine` has no foreign key to `StockLevel`, so a line outlives a removed level and approval marks it SkippedGone (§8).
  - a one-at-a-time gate per organization. As health does, the daily run waits up to 60 s, while "Recalculate now" waits 0 s and answers 409 at once when a calculation is running;
  - `RunDailyAsync` registered in `PlatformJobs`, skipping organizations already calculated today.
- **"Recalculate now"** (`POST /api/stock-optimisation/recalculate`) needs `inventory.manage`.
- **Saving the stock settings** does not recalculate in the request; it says "applies at the next calculation" and offers the button. This is the lesson from 0.37.0 I2/I3.

### 8. Stock level changes (apply with approval)

- **Entities:**
  - `StockLevelChange`: `Number` (SLC-000001 style, through the existing numbering if it fits, else a per-organization counter), `Status`, `ProposedBy`/`At`, `DecidedBy`/`At`, `Note` and `RejectReason`.
    - `Status` is Proposed, Applied, Rejected or Withdrawn.
  - `StockLevelChangeLine`: `StockLevelId`, `PartId`, `StoreId`, the old four, the new four, `Result` (Pending, Applied, SkippedChanged, SkippedGone) and the before/after value and stock-outs.
- **Propose:** `POST /api/stock-level-changes` with recommendation ids or a filter ("all in this view"), up to 5,000 lines. Needs `inventory.manage`.
  - Lines whose recommendation equals the current levels are dropped.
  - New and NotEnoughHistory rows cannot be proposed.
  - A level already in another Proposed change is refused with the change's number.
- **Approve:** `POST /api/stock-level-changes/{id}/approve` needs the new permission **`inventory.approveLevels`** ("Approve stock level changes").
  - Every line's level is checked first, and an approval of more than 5,000 lines is refused.
  - The proposer cannot approve their own change: "You can't approve your own change."
  - Approving applies every line in one transaction, through tracked entities, so the existing field audit records each level as a part edit by the approver.
  - A line is applied only if the level's four values still equal the old values; otherwise it is SkippedChanged.
  - One `AuditLog.Event` records "Stock level change SLC-… applied: N applied, M skipped".
- **Reject** (with a reason) needs `inventory.approveLevels`. **Withdraw** is for the proposer while the change is Proposed.
- **With `NeedsApproval` off,** proposing with `inventory.manage` applies at once: Status Applied, decided by the proposer.
- **`GET /approvals/mine`** also lists Proposed stock level changes for people with `inventory.approveLevels` (not their own), with the count.
- **Site rule:** a person sees and proposes only levels in stores on their sites, following the existing inventory endpoints' site rule. Approving needs every line's store to be on the approver's sites.
  - **How** (pre-flight F6): `StockRecommendation` and `StockLevelChangeLine` carry the store's site query filter, as `StockLevel` does. A `StockLevelChange` is visible when any of its lines is. Approving with fewer visible lines than the change holds answers 403.

### 9. Reading

All reads need `inventory.view`. Money facts need `inventory.view` (stock value is already visible there).
- **`GET /api/stock-optimisation`:**
  - Filters: site, store, class, kind, critical spare, search, "changes only" (recommended ≠ current).
  - Pages of 100; sort by excess value, by stock-out reduction or by part.
  - Totals for the whole filter: before/after value, before/after stock-outs, excess, count by kind.
- **`GET /api/stock-optimisation/{stockLevelId}`:** the full trace, with the monthly demand series, lead-time samples (up to 24) and the "why" lines as keys plus values. The web renders them in English or Arabic.
- **`GET /api/stock-optimisation/slow`:** the slow list (§5) with value, last use, Kind and "used in" stores.
- **`GET /api/stock-optimisation/critical-spares`:** a row per critical spare per covered site (§1), including serial-tracked parts.
  - Columns: the stores on that site holding it, total on hand (serial parts: units in stock), the required minimum (the larger of n and the sum of the site's recommended minimums), status (OK / Below minimum / None held), why it is critical (flag or the protected assets, up to 5 plus a count) and lead time.
  - "None held" means the site has no store level for the part, or all its levels hold 0.
- **Organization-wide facts** (pre-flight F14):
  - The facts behind the numbers are worked out by the service in its full-organization context and kept in `Facts`: covered sites, lead-time samples, "used in" stores and protected assets.
  - The critical-spares check is built by the service, then filtered to the reader's sites.
  - So a site-limited reader sees only their rows, but never facts computed from their sites alone.
- **`GET /api/stock-optimisation.xlsx`:** the list as Excel, up to 5,000 rows, with the existing truncation header.
- **`POST /api/stock-optimisation/{stockLevelId}/explain`:** the AI explanation (§10).

### 10. AI explanation

- **The call:** a new `AiFeature.StockLevels` (appended), and a nullable `AiCall.PartId`.
- **The prompt** carries only this level's numbers, the why lines and the user's language. It asks for at most 3 sentences, no new numbers, and no advice to change anything other than the recommendation.
- **Caching:** the answer is stored on the recommendation. A second request returns the cache without calling AI.
- **Who sees the button:** it shows when the organization's AI is on and the person has `inventory.view`. Diagnose's work-order permissions would hide it from storekeepers. Allowance and over-limit messages are the existing ones.
- **Which levels:** only levels with numbers (not New or NotEnoughHistory).

### 11. Reports

- **`stock-recommendations`:** part, store, site, class, service level, demand a month, lead time (source), current and recommended four, value before/after, excess value, kind. Filters: site, store, kind.
- **`critical-spares`:** as `GET …/critical-spares`. Filter: site.
- Both are bilingual, capped at 5,000 with "the first 5,000"; summaries count all.

### 12. Settings

- **`GET`/`PUT /api/settings/stock`** needs `settings.manage`, the same as health. It validates the ranges above and audits through `SettingsDiff`.
- The general `PUT /settings` keeps the block.
- **Web:** Settings › Stock optimisation:
  - the service level per class;
  - history months, default lead time, order cover, the EOQ costs (off when ordering cost is blank);
  - slow and obsolete days, critical spare minimum, unlinked class, needs approval;
  - "Recalculate now".

### 13. Web

- **Inventory › "Stock levels"**, a new tab, gated by `inventory.view`. Its sub-tabs:
  - **Recommendations.** The filters; four summary cards (stock value now → recommended, stock-outs a year now → recommended, excess value, how many to change); then the table with selection. "Propose selected" and "Propose all in view" need `inventory.manage`. A row opens a drawer with the why lines, the monthly demand bars, the lead-time samples, current vs recommended, and "Explain" (AI).
  - **Slow and obsolete.** List with value, last use, Kind and "used in". Selection plus "Propose their recommendations" creates a stock level change (§8; `inventory.manage`); for slow and obsolete Kinds that means stop re-ordering. Per row:
    - Move opens the existing transfer dialog, prefilled;
    - Write off opens the existing adjustment dialog, prefilled. Both need `inventory.transact`, as today.
  - **Critical spares.** Status badges and the protected assets.
  - **Changes.** The list, a detail page with lines and results, and approve / reject / withdraw.
- **Elsewhere:** "My approvals" shows stock level changes.
- **Arabic and phone:** Arabic everywhere. The phone layout scrolls the tables, like the 0.37.0 heat map.

### 14. The R28 carry-over fix

- `HealthMath.EndOfLife(effectiveAge, expectedLife, today)` (HealthMath.cs:135) returns null when `expectedLife <= 0`, with a test.
- The "no expected life" queue counts `ExpectedLifeYears <= 0` (and a category life ≤ 0) as missing, with a test.
- The guide and changelog say so.

### Permissions and migration

- **New permission** `inventory.approveLevels` (group Inventory).
  - **New organizations:** Administrator and Maintenance Manager get it through `TenantProvisioning.DefaultRoles`.
  - **Existing organizations:** the migration appends it to roles named Administrator and Maintenance Manager. This is the 0.16.1 purchase-request precedent (`20261123060348_PurchaseRequests.cs:421`).
  - So a storekeeper with `inventory.manage` proposes, and a manager approves.
- **One migration:** `StockRecommendations`, `StockLevelChanges`, `StockLevelChangeLines`, `AiCalls.PartId`.
  - `StockRecommendations` and the change tables join the activity-log exclusions where needed (recommendations are recalculated, not edited). Changes are audited through their own event plus the level field audit.
- **Organization export:**
  - Changes and lines are included, because they are history.
  - Recommendations are excluded, because they can be recalculated.
- **Sample data:** none needed beyond what exists. The calculation runs after a sample load, as health does since 0.37.0.

## Real-data check

On the throwaway Cmms036 (MEG and EGA, port 8082, rebuilt from the branch head):
1. **Timings:** "Recalculate now" on MEG and EGA, the list with totals, critical spares and slow/obsolete. Anything above 30 s for the recalculation is a finding; above 45 s, "Recalculate now" must move to the background before release, because of CloudFront's 60 s limit.
2. **Demand:** for 3 parts, the demand total against the parts-consumption report and SQL.
3. **Lead time:** how many parts have actual lead times. The imports may have no PO links, in which case planned and default lead times dominate; report the split.
4. **Distribution:**
   - counts by kind;
   - value before/after totals;
   - the 10 largest increases and decreases, checked by hand for sense.
5. **Critical spares:** counts by status; 3 rows spot-checked against `AssetPart`.
6. **Apply:**
   - propose 3 lines and approve them with a second permission holder (the API only; no passwords). If no second person can be used, switch `NeedsApproval` off for the throwaway and apply. Confirm the levels and the proposal change.
   - edit one level after proposing and confirm it is skipped;
   - restore everything.
7. **Arabic:** list and both reports. The screen check is the owner's job.
8. **Logs:** 0 exceptions.

## Size

M+ (about 2 days), 10 tasks:
1. Settings, entities, migration, permission and the R28 fix.
2. `StockMath` (pure).
3. Facts and the service, with the daily job.
4. Read endpoints and settings endpoints.
5. Changes and approvals.
6. Reports.
7. AI explain.
8. Web Recommendations.
9. Web Slow, Critical spares, Changes and Settings.
10. Docs and changelog.

## Left to the builder

- The change number format and its counter.
- Exact table column widths.
- Query shapes, provided each recalculation stays one grouped ledger query plus one PO query per organization (no per-level queries).
- The drawer layout and the chart component (reuse the 0.37.0 Mantine charts).

## Calls made for the owner

These are recorded as rulings in the ledger. The builder check's 7 questions are answered in the design as R1–R7.
- **Service levels:** Critical 99 / High 97.5 / Medium 95 / Low 90.
- **History:** twelve whole months, with a flat average and its variation (no seasonality).
- **Approval:** on by default, and nobody approves their own change. A one-person team can switch it off. Maintenance Manager approves, as for purchase requests.
- **When levels change:** a daily calculation computes, but levels change only through an approved change.
- **Critical spares:** insurance (minimum n, re-order at n − 1, buy 1) only on covered sites. A part flagged critical with no asset list is covered on every site where it has a level.
- **Use:** issues, transfers out and kit assembly all count, so feeder stores and kit components are not marked obsolete.
- **New stock:** stock that has never been used and is younger than the slow-moving age gets no recommendation (Kind New).
- **Slow and obsolete:** slow-moving at 180 days and obsolete at 730. Critical spares on covered sites are never on the slow list.
- **Scope:** serial-tracked parts are left out of recommendations, but are in the critical-spares check. Shelf-life parts are included.
- **AI:** it only explains, on request, and the answer is cached. Anyone with `inventory.view` can ask, when the organization's AI is on.
