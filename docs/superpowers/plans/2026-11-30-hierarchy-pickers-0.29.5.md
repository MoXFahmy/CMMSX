# CMX 0.29.5 Hierarchy Pickers Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Wherever CMX asks for a site, a location and an asset together, the three behave as one linked group:
- a site narrows the locations;
- a location narrows the assets (including the places below it);
- an asset fills its location and site.

The server refuses an asset that isn't at the chosen location.

**Architecture:** One server check (`Places.CheckAsync`) runs inside the existing work-order, request and PM validation. It reaches the phone through the same paths. One tree-aware `/assets/lookup` serves every asset box. On the web, one pure function (`placeChange`) holds every narrowing, filling and clearing rule. One hook (`usePlaceFields`) and its grid wrapper (`PlacePicker`) replace today's `LocationPicker` + `AssetPicker` pairs on every form and filter. A source guard test stops new screens from bypassing it.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, xUnit + `SkippableFact` against SQL, React 19 + Mantine 8 + react-query, Vitest. The web tests have no DOM: pure functions, `renderHtml` static render, and source-scanning tests.

**Spec:** `docs/superpowers/specs/2026-11-30-hierarchy-pickers-0.29.5-design.md`. It was approved on 30 Nov 2026, with Q1–Q6 as recommended and approach A. Read sections 3, 6 and 7 before any task.

## Global Constraints

**The approved rules (Q1–Q6)**

- **Q1:** a location includes every place below it.
- **Q2:** components are listed under their parent, can be picked, and are placed by their own location.
- **Q3:** in forms, a site change clears the location and asset that aren't in it. A location change keeps the asset only if it is at that location or below. Every clear shows a note and is never silent.
- **Q4:** any order works:
  - a location fills its site;
  - an asset fills site and location (form mode: the asset's location wins);
  - a person who sees one site starts with it filled.
- **Q5:** no new access rules. Pickers only offer what the server returns for that person. Branch-limited people still need a location or an asset (`Access.RequireLocation`, unchanged).
- **Q6:** "asset at the location or below it" is checked on create, and on an edit only when site, location or asset changed. Approving a request compares against the request's own place. Background creation (`PmGenerator`, `WorkGroups`, checklist follow-ups) and the importer never run the check.

**Rules decided in this plan (state them in the report)**

- **Filter mode:** picking an asset sets the site, keeps the location if the asset is at or below it, and otherwise clears it. It never narrows the location to the asset's own place, so the asset's history from before a move still lists.
- **Asset form, parent box:** narrowed by site only (`assetScope: 'site'`). Picking a parent fills an empty location.
- **PM rounds:** stay site-checked on the server. The web narrows the rounds editor by location when one is set.

**Exact copy**

Server messages (each needs an entry in `server/FourC.Cmms.Api/Localization/ar.json`):

| English | Arabic |
|---|---|
| "The asset isn't at this location or below it." | "الأصل ليس في هذا المكان ولا فيما تحته." |
| "The parent asset must be at the same site." | "يجب أن يكون الأصل الأعلى في الموقع نفسه." |

The existing messages "Location must belong to the selected site." and "Asset must belong to the selected site." stay unchanged.

Web keys (each needs `en.json` and `ar.json` entries; `locales.test.ts` enforces this):

| Key | English | Arabic |
|---|---|---|
| `place.clearedLocation` | "{{location}} cleared: it isn't at the chosen {{site}}." | "أُزيل {{location}} لأنه ليس في {{site}} المختار." |
| `place.clearedAsset` | "{{asset}} cleared: it isn't at the chosen {{location}}." | "أُزيل {{asset}} لأنه ليس في {{location}} المختار." |
| `place.showMore` | "Show more" | "عرض المزيد" |
| `place.inParent` | "in {{number}}" | "ضمن {{number}}" |

Pass the organization's terms: `location: terms.location`, `asset: terms.asset`, and `site` / `location` lower-cased mid-sentence, as `SiteSwitch.tsx:32` does.

**Technical limits**

- **No database change and no migration.**
- `/assets/lookup` keeps returning a JSON **array**. Its new parameters are optional. Defaults are `limit` 30, `offset` 0; `limit` is clamped to 1–100.
- The server shares no text with the web. Arabic for server texts lives only in `ar.json`.

**Tests**

Run them one at a time. The SQL container runs out of memory under parallel suites.

- Server: `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/hierarchy-0.29.5 /Users/mohamedfahmy/Projects/cmx-helpers/cmx-test "FullyQualifiedName~<Class>"`
- Web: `WT=… /Users/mohamedfahmy/Projects/cmx-helpers/cmx-web <pattern>`
- Test classes follow `BranchAccessTests`: `public class XTests(ApiFixture fx) : IClassFixture<ApiFixture>`, `[SkippableFact]`, `Skip.IfNot(fx.Enabled, …)`. Use the helpers in `Loop` (`OrgAsync`, `Ok`, `Bad`, `Id`) and `SiteAccessTests.UserAsync(fx, admin, role, siteIds, locationIds)`.

**Process**

- Commits go on `feature/hierarchy-0.29.5` only, with the trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Never push, merge or release without the owner's OK.

## Review Focus

1. **An asset with no location** (placed at site level), picked while a location is chosen:
   - form mode: the location becomes empty (the asset's location);
   - the server refuses such an asset together with a location.

   Tests in Task 4 (`asset with no location empties the location in a form`) and Task 1 (`Asset_without_a_location_cannot_go_with_a_location`).
2. **Typing a search while a location is chosen** stays inside that location and the places below it. It never jumps to the whole site. Test in Task 2 (`Search_stays_inside_the_location`).
3. **Switching language or a background refetch mid-form** (the 0.29.2 lesson) never clears or refills a field. Only a person's edit runs `placeChange`, and the single-site prefill runs only while the site is empty. Test in Task 4 (`initialSite fills only an empty site and only for one site`). Task 5 states the rule in the hook.
4. **A stale filter address** (`?locationId=` from another site, or a place since deleted) must not crash. The first site edit clears the unknown location. Test in Task 4 (`an unknown location is cleared when the site changes`).
5. **A branch-limited person:**
   - saving a work order with only an asset is accepted, and the location is filled from the asset;
   - their location list shows their branch as top places.

   Tests in Task 1 (`Branch_limited_person_saves_with_only_an_asset`) and the existing `locationOptions.test.ts` case, which is kept.

## File map

| Area | Files |
|---|---|
| Server | Create `Features/Places.cs`, `Features/AssetTree.cs`. Modify `Features/WorkOrderEndpoints.cs`, `WorkRequestEndpoints.cs`, `PmEndpoints.cs`, `AssetEndpoints.cs`, `PlanningBoardEndpoints.cs`, `TechEndpoints.cs`, `Localization/ar.json` |
| Server tests | Create `PlaceRulesTests.cs`, `AssetLookupTests.cs`, `AssetTreeTests.cs`, `PlaceFilterTests.cs`. Add to `TechTests.cs` |
| Web shared | Create `web/src/components/place/{placeChange.ts, placeChange.test.ts, usePlaceFields.tsx, PlacePicker.tsx, PlacePicker.test.tsx, placeText.ts, placeText.test.ts, placeScreens.test.ts}`. Modify `components/AssetPicker.tsx`, `components/AssetListEditor.tsx`, `api/types.ts`, `locales/{en,ar}.json` |
| Web screens | `pages/work/{WorkOrderFormPage,WorkRequestsPage,WorkOrdersPage}.tsx`, `pages/pm/{PmScheduleFormPage,PmPage,MeasurementPointsTab}.tsx`, `pages/assets/{AssetFormPage,AssetDetailPage,AssetsPage}.tsx`, `pages/contracts/ContractFormPage.tsx`, `pages/settings/AssetGroupsSettings.tsx`, `pages/inventory/PartUnits.tsx`, `pages/planning/PlanningPage.tsx`, `pages/reports/ReportsPage.tsx`, `tech/{JobPage,PlacePage,types}.tsx/ts` |
| Docs | `docs/SITES_AND_ACCESS.md`, `docs/TECHNICIAN_APP.md`, `CHANGELOG.md` |

---

### Task 0: Baseline

- [ ] **Step 1:** In `.worktrees/hierarchy-0.29.5` (branch `feature/hierarchy-0.29.5`, which already holds the design and this plan), run the full server suite once, then the web suite once. Record the pass counts in the ledger. Any failure on the untouched baseline: stop and report it.

### Task 1: The server place check

**Files:**
- Create `server/FourC.Cmms.Api/Features/Places.cs`.
- Modify `WorkOrderEndpoints.cs` (`ValidateAsync` :869, PUT :309), `WorkRequestEndpoints.cs` (`ValidateAsync` :339, `ApproveCoreAsync` :240), `PmEndpoints.cs` (`ValidateScheduleAsync` :786), `AssetEndpoints.cs` (`ValidateAsync` :460), `Localization/ar.json`.
- Test: `PlaceRulesTests.cs`, plus one test in `TechTests.cs`.

**Interfaces — Produces:**
- `public sealed record Places.Place(Guid SiteId, Guid? LocationId, Guid? AssetId);`
- `public const string Places.AssetNotHere = "The asset isn't at this location or below it.";` and `Places.ParentElsewhere = "The parent asset must be at the same site.";`
- `public static Task Places.CheckAsync(CmmsDbContext db, Validator v, Places.Place now, Places.Place? before, CancellationToken ct)`. It:
  - adds the two existing site messages (moved here from the four validators);
  - when `before` is null or `before != now`, adds `AssetNotHere` on `"assetId"`. This happens when both `now.AssetId` and `now.LocationId` are set and either the asset has no location, or the asset's location `Path` doesn't start with the chosen location's `Path`.
- `WorkOrderEndpoints.ValidateAsync(WorkOrderInput i, CmmsDbContext db, CancellationToken ct, Guid? currentTeamId = null, Places.Place? before = null)`.

- [ ] **Step 1: Write the failing tests** in `PlaceRulesTests`. The private `TreeAsync` builds:
  - from `Loop.OrgAsync`: site S1 with B1 › F1 › R1, B2, and assets `aR1` (in R1), `aB2` (in B2) and `aSite` (no location);
  - a second site S2 with location L2 and asset `aS2`.

  Tests:
  - `Work_order_asset_outside_the_location_is_refused`: POST `/api/work-orders` with location B1 and asset aB2 → 400, `errors.assetId[0] == Places.AssetNotHere`.
  - `Work_order_asset_below_the_location_is_accepted`: location B1 and asset aR1 → 201.
  - `Asset_without_a_location_cannot_go_with_a_location`: location B1 and asset aSite → 400 on `assetId`. With no location → 201.
  - `Old_work_order_saves_while_its_place_is_unchanged`:
    - create a work order at R1 with aR1;
    - POST `/api/assets/{aR1}/transfer` `{ siteId: S1, locationId: B2, reason: "moved" }`;
    - PUT the work order with only a new title → 200;
    - PUT with location F1 → 400 on `assetId`.
  - `Request_asset_outside_the_location_is_refused`: POST `/api/work-requests`, B1 + aB2 → 400 on `assetId`.
  - `Approving_a_request_whose_asset_moved_still_works`: request at R1 with aR1, transfer aR1 to B2, approve → 200 and a work order exists.
  - `Pm_schedule_asset_outside_the_location_is_refused`: POST, then a PUT with the place unchanged after a transfer → 200.
  - `Parent_asset_at_another_site_is_refused`: POST `/api/assets` at S1 with `parentAssetId = aS2` → 400, `errors.parentAssetId[0] == Places.ParentElsewhere`.
  - `Branch_limited_person_saves_with_only_an_asset` (Review Focus 5): user limited to B1, POST a work order with asset aR1 and no location → 201, and GET shows `locationId == R1`.
  - `Place_messages_have_Arabic`: the first refusal again with `Accept-Language: ar` → `errors.assetId[0] == "الأصل ليس في هذا المكان ولا فيما تحته."`.

  In `TechTests`, add `Phone_request_with_an_asset_outside_its_location_is_rejected`: `request.create` with `assetId` (asset at site A, location 1) and `locationId` = another location of site A → status `"rejected"`.
- [ ] **Step 2:** Run `PlaceRulesTests` and the new `TechTests` case. Expect FAIL: unknown constants, and the work order is created.
- [ ] **Step 3: Implement.**
  - Write `Places.CheckAsync`.
  - Replace the two site lines in each of the three validators with a call to it:
    - work orders pass `before` through the new parameter;
    - the PUT passes `new(w.SiteId, w.LocationId, w.AssetId)`, read from the loaded entity before any change;
    - `ApproveCoreAsync` passes `new(r.SiteId, r.LocationId, r.AssetId)`;
    - requests pass `null`;
    - PM passes the stored schedule's place when `id` is set (one projection query).
  - In the asset validator, add the parent check. It runs only on create, or when `ParentAssetId` or `SiteId` differs from the stored asset.
  - Add both Arabic entries.
- [ ] **Step 4:** Run `PlaceRulesTests`, `TechTests`, `WorkTests`, `PmTests`, `PmRoundTests`, `BranchAccessTests`, `SiteAccessTests`, `ArabicCoverageTests`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): the server checks that the asset is at the location`.

### Task 2: An asset lookup that knows the tree

**Files:**
- Create `server/FourC.Cmms.Api/Features/AssetTree.cs`.
- Modify `AssetEndpoints.cs` (`/lookup` :90, `FilterAsync` :358, costs :112–119).
- Test: `AssetTreeTests.cs` (pure, no SQL) and `AssetLookupTests.cs`.

**Interfaces — Produces:**
- `public static IReadOnlyList<(Guid Id, int Depth)> AssetTree.Order(IReadOnlyList<(Guid Id, string Number, Guid? ParentId)> assets)`. Roots are sorted by number, each followed depth-first by its components sorted by number. A component whose parent isn't in the list is a root.
- `public static Task<HashSet<Guid>> AssetTree.WithComponentsAsync(CmmsDbContext db, Guid assetId, CancellationToken ct)`. It returns the asset and all its components at every level (the costs endpoint's loop, moved).
- `internal static Task<IQueryable<Asset>> AssetEndpoints.AtOrBelowAsync(CmmsDbContext db, IQueryable<Asset> q, Guid locationId, CancellationToken ct)`. This is the path query `FilterAsync` already uses, extracted.
- `public sealed record AssetEndpoints.AssetLookupItem(Guid Id, string AssetNumber, string Name, Guid SiteId, string SiteName, Guid? LocationId, string? LocationPath, Guid? ParentAssetId, string? ParentNumber, int Depth);`
- `GET /api/assets/lookup?search&excludeId&siteId&locationId&offset&limit` → `AssetLookupItem[]`.
  - With no search and a `siteId` or `locationId`: tree order (`AssetTree.Order` over all matches, then `offset`/`limit`).
  - With a search: number order, `Depth` 0, `ParentNumber` set.
  - Spare units stay out unless searched, as today.
  - `LocationPath` comes from `LocationEndpoints.ResolvePathNamesAsync` ("B1 › F1 › R1").

- [ ] **Step 1: Write the failing tests.**
  - `AssetTreeTests`:
    - `Order_puts_components_under_their_parent_by_number`: L1 (root), G1 (parent L1), M1 (parent G1), L2 (root) → `[L1:0, G1:1, M1:2, L2:0]`.
    - `A_component_whose_parent_is_missing_is_a_root`.
  - `AssetLookupTests`, using the Task 1 tree (copy `TreeAsync` or share it as `internal static` in `PlaceRulesTests`):
    - `Lookup_by_location_includes_places_below_it_and_nothing_else`: `locationId=B1` → exactly aR1, plus any assets at B1 or F1. Never aB2 or aS2.
    - `Lookup_lists_components_under_their_parent`: asset Line in R1 with components Gearbox › Motor → ids in that order, depths 0, 1, 2.
    - `Lookup_pages_past_thirty`: 35 assets in R1. `offset=0` → 30. `offset=30` → 5. No overlap.
    - `Search_stays_inside_the_location` (Review Focus 2): `locationId=B1&search=AC` → aR1 only, even though aB2 also matches "AC".
    - `Search_shows_the_parent_of_a_component`: `search=Motor` → `parentNumber` = Gearbox's number.
    - `Lookup_returns_site_name_and_location_path`: aR1 → `siteName == "Site"`, `locationPath == "B1 › F1 › R1"`.
    - `Lookup_respects_the_person_access`: a person limited to B1 asks `siteId=S1` → only assets under B1. A person limited to S2 never gets S1's assets.
- [ ] **Step 2:** Run both classes. Expect FAIL.
- [ ] **Step 3: Implement** `AssetTree` and the new `/lookup`.
  - Make `FilterAsync` and the costs endpoint use `AtOrBelowAsync` and `WithComponentsAsync`.
  - In tree mode, load only `(Id, AssetNumber, ParentAssetId)` for all matches. Load full details only for the page.
- [ ] **Step 4:** Run `AssetTreeTests`, `AssetLookupTests`, `AssetCostTests`, `ApiTests`, `SerialGuardTests`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): asset lookup by location, in tree order, paged`.

### Task 3: List filters follow the tree

**Files:**
- Modify `WorkOrderEndpoints.cs` (list filter :778–783), `WorkRequestEndpoints.cs` (`RequestFilter` :33, query :58–64), `PmEndpoints.cs` (`PmScheduleFilter`, list :90–95, `ForecastAsync` :1050), `PlanningBoardEndpoints.cs` (`/board` :82–106).
- Test: `PlaceFilterTests.cs`.

**Interfaces:**
- Consumes `AssetTree.WithComponentsAsync`.
- Produces:
  - `RequestFilter.LocationId` (`Guid?`): requests at that place or below.
  - `PmScheduleFilter.LocationId` (`Guid?`): a schedule whose own location, or whose asset's location, is at that place or below.
  - `ForecastAsync(…, int perSchedule = 400, int total = 5000, Guid? locationId = null)`.
  - `/planning/board?…&locationId=`: work and forecast PMs at that place or below.
  - The work-order, PM and request asset filters include the asset and all its components (work orders and PMs also keep round membership and, for PMs, group membership).

- [ ] **Step 1: Write the failing tests** in `PlaceFilterTests`:
  - `Work_order_asset_filter_includes_grandchild_components` (Line › Gearbox › Motor, a work order on Motor, filter `assetId=Line` → listed);
  - `Pm_asset_filter_includes_grandchild_components`;
  - `Request_list_filters_by_location_and_below`;
  - `Request_asset_filter_includes_components`;
  - `Pm_list_filters_by_location_and_below` (one schedule with location R1, one with only an asset in R1, one in B2; filter B1 → the first two);
  - `Planning_board_filters_by_location` (jobs in R1 and B2, `locationId=B1` → only the R1 job);
  - `Work_order_location_filter_includes_places_below` (pins today's behaviour).
- [ ] **Step 2:** Run. Expect FAIL.
- [ ] **Step 3: Implement.** Exports share the same filter classes, so they follow automatically.
- [ ] **Step 4:** Run `PlaceFilterTests`, `WorkTests`, `PmTests`, `PmCalendarApiTests`, `AnnualPlanTests`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): list filters include places below and components`.

### Task 4: The place rules on the web, as one pure function

**Files:**
- Create `web/src/components/place/placeChange.ts` and `placeChange.test.ts`.

**Interfaces — Produces:**
- `export type PlaceValue = { siteId: string | null; locationId: string | null; assetId: string | null };`
- `export type PlaceAsset = { id: string; siteId: string; locationId: string | null };`
- `export type PlaceMode = 'form' | 'filter';`
- `export type AssetScope = 'location' | 'site';`
- `export type PlaceEdit = { kind: 'site'; siteId: string | null } | { kind: 'location'; locationId: string | null } | { kind: 'asset'; asset: PlaceAsset | null };`
- `export type PlaceResult = { value: PlaceValue; cleared: ('location' | 'asset')[] };` `cleared` lists only fields that had a value and became null.
- `export function placeChange(value: PlaceValue, edit: PlaceEdit, ctx: { locations: HierarchyLocation[]; asset: PlaceAsset | null; mode: PlaceMode; assetScope: AssetScope }): PlaceResult`
- `export function isAtOrBelow(locations: HierarchyLocation[], locationId: string | null, underId: string): boolean`. It walks `parentId`, stopping after `locations.length` steps.
- `export function initialSite(sites: { id: string }[], value: PlaceValue): string | null`. Returns the only site's id when there is exactly one site and `value.siteId` is null; otherwise null.

- [ ] **Step 1: Write the failing tests** (`describe('place rules (0.29.5)')`), one `it` per rule. Fixture: sites S1 and S2; B1 › F1 › R1 and B2 in S1; L2 in S2.
  - `a site keeps a location of that site and clears one of another`
  - `a site change clears an asset of another site, with a note`: `cleared: ['asset']`
  - `clearing the site clears location and asset`
  - `a location fills its site`
  - `a location keeps an asset at or below it and clears one elsewhere`: R1 asset with B1 → kept. B2 asset with B1 → `cleared: ['asset']`.
  - `the parent scope keeps any asset of the same site when the location changes`
  - `a form asset fills site and its own location`: S2 asset while S1/B1 is chosen → `{ S2, its location, id }`, `cleared: []`.
  - `asset with no location empties the location in a form` (Review Focus 1)
  - `a filter asset keeps a location that holds it and clears one that doesn't`
  - `the parent scope fills an empty location and keeps a chosen one`
  - `clearing the asset leaves site and location`
  - `an unknown location is cleared when the site changes` (Review Focus 4)
  - `isAtOrBelow walks up the tree`
  - `initialSite fills only an empty site and only for one site` (Review Focus 3)
- [ ] **Step 2:** `cmx-web placeChange`. Expect FAIL.
- [ ] **Step 3:** Implement the three functions.
- [ ] **Step 4:** `cmx-web placeChange`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): place rules as one tested function`.

### Task 5: The shared place fields

**Files:**
- Create `web/src/components/place/usePlaceFields.tsx`, `PlacePicker.tsx`, `PlacePicker.test.tsx`.
- Modify `components/AssetPicker.tsx`, `api/types.ts` (if the lookup type lives there), `locales/en.json`, `locales/ar.json`.

**Interfaces:**
- Consumes Task 4's functions, and `locationOptions` and `useHierarchy` from `LocationPicker.tsx`.
- Produces:
  - `AssetOption` becomes `{ id: string; assetNumber: string; name: string; siteId?: string; siteName?: string; locationId?: string | null; locationPath?: string | null; parentAssetId?: string | null; parentNumber?: string | null; depth?: number }`. The optional fields keep existing `initial` objects valid.
  - `AssetPicker` gains `locationId?: string | null`. It pages with `useInfiniteQuery` (offset, page of 30; there is a next page when a page is full). A last option, value `'__more'` labelled `place.showMore`, fetches the next page and is never stored as the value. Each option is indented `depth × 12px`. Its second dimmed line is `locationPath`, or `place.inParent` for a search hit with `parentNumber`.
  - `export type PlaceFieldsProps = { value: PlaceValue; onChange: (v: PlaceValue) => void; mode: PlaceMode; withLocation?: boolean /* true */; withAsset?: boolean /* true */; assetScope?: AssetScope /* 'location' */; fixedSiteId?: string; assetLabel?: string; assetDescription?: string; excludeAssetId?: string; initialAsset?: AssetOption | null; errors?: Partial<Record<keyof PlaceValue, React.ReactNode>>; required?: boolean /* true in form mode */; onAssetPicked?: (a: AssetOption | null) => void };`
  - `export function usePlaceFields(p: PlaceFieldsProps): { site: React.ReactNode; location: React.ReactNode; asset: React.ReactNode }`. Each field is null when it isn't shown.
  - `export function PlacePicker(p: PlaceFieldsProps & { cols?: number })` renders the three fields in a `SimpleGrid`, with `cols` defaulting to 2.

  Behaviour:
  - **Site box:** `terms.site` label. Form mode: required and not clearable. Filter mode: clearable. Hidden when `fixedSiteId` is set; the value's `siteId` is then treated as `fixedSiteId`.
  - **Location box:** always enabled.
    - With a site: `locationOptions(locations, siteId)`.
    - Without a site: every visible site's options, labelled `"<site name> › <path>"`.
    - The bilingual filter is kept from `LocationPicker`.
  - **Asset box:** `AssetPicker` with `siteId` and, for `assetScope 'location'`, `locationId`.
  - **Edits and notes:**
    - Every edit calls `placeChange` with the hook's remembered picked asset.
    - The remembered asset starts from `initialAsset`. When that lacks `siteId` or `locationId` (an edit screen passes only id, number and name), the hook takes the value's current `siteId` and `locationId` as the asset's place. If that is wrong for an old record, the server check refuses a changed location with `AssetNotHere`.
    - `cleared` shows `place.clearedLocation` or `place.clearedAsset` as the field's `description` until the next edit.
    - An error from `errors` wins over the note.
  - **Single-site prefill:** form mode only, on hierarchy load. It calls `onChange` with `initialSite(...)` once, and only while the value's site is empty (Review Focus 3). Nothing else may call `onChange` without a person's edit.

- [ ] **Step 1: Write the failing tests** in `PlacePicker.test.tsx` (static `renderHtml`, no data loaded):
  - `form mode shows site, location and asset boxes with the organization's words`: labels "Site", "Location", and the given asset label;
  - `filter mode marks nothing required`;
  - `withAsset false shows no asset box`;
  - `a fixed site hides the site box`;
  - `an error shows instead of a cleared note`: render with `errors.assetId` "Bad" → contains "Bad".

  Also in `locales.test.ts`: no change needed; it fails until the four keys exist in both files.
- [ ] **Step 2:** `cmx-web PlacePicker`. Expect FAIL.
- [ ] **Step 3:** Implement `AssetPicker` changes, `usePlaceFields`, `PlacePicker`, and the four locale keys in English and Arabic.
- [ ] **Step 4:** `cmx-web PlacePicker`, `cmx-web locales`, `cmx-web CodeSelect`. Then `cmx-web-build` (type check plus build). Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): one shared site, location and asset field group`.

### Task 6: Forms use the shared fields

**Files:**
- Modify:
  - `pages/work/WorkOrderFormPage.tsx:174–177`;
  - `pages/work/WorkRequestsPage.tsx:170–173` (`RequestFormModal`);
  - `pages/pm/PmScheduleFormPage.tsx:206–208`;
  - `components/AssetListEditor.tsx`;
  - `pages/assets/AssetFormPage.tsx:159–161`;
  - `pages/assets/AssetDetailPage.tsx:294`.

**Interfaces:**
- Consumes `PlacePicker` and `usePlaceFields`.
- Produces `AssetListEditor` with a new prop `locationId?: string | null`, which narrows its add box.

- [ ] **Step 1: Work order and request forms.** Use `<PlacePicker mode="form" …>` with `value` = the form's `{ siteId, locationId, assetId }`, `onChange` → `form.setValues`, `errors` from the form, and `initialAsset` as passed today.
  - The request modal's existing "people the site can't tell" effect still runs on `siteId` changes.
- [ ] **Step 2: PM schedule form.**
  - Target `asset`: `PlacePicker` with the asset box (on asset change, also set `meterId: null`).
  - Targets `location`, `group` and `several`: `withAsset={false}`.
  - `several`: `AssetListEditor locationId={v.locationId}`.
  - A site change empties `roundAssets`, as today.
- [ ] **Step 3: Asset form.** `PlacePicker mode="form" assetScope="site"`, with:
  - `assetLabel={t('assets.parent')}` and `assetDescription={t('assets.parentHint')}`;
  - `excludeAssetId={id}`;
  - `value.assetId` mapped to and from `parentAssetId`.

  Asset detail "move": `PlacePicker withAsset={false}`.
- [ ] **Step 4:** `cmx-web-build`, then `cmx-web` (whole suite). Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): work order, request, PM and asset forms follow the tree`.

### Task 7: The asset-list screens narrow by place

**Files:**
- Modify:
  - `pages/pm/MeasurementPointsTab.tsx:117`;
  - `components/AssetListEditor.tsx`;
  - `pages/contracts/ContractFormPage.tsx:122`;
  - `pages/settings/AssetGroupsSettings.tsx:107`;
  - `pages/inventory/PartUnits.tsx:153`.

- [ ] **Step 1: `AssetListEditor`.** Add the prop `narrow?: boolean`. When it is set, the editor renders `PlacePicker mode="filter" withAsset={false}` above its add box. The chosen site and location feed the add box. Measurement points pass `narrow`.
- [ ] **Step 2: Contract assets and asset-group members.** Use `PlacePicker mode="filter"` with `fixedSiteId` (the contract's or the group's site, when set) and `onAssetPicked` to add the asset, then clear the asset box.
- [ ] **Step 3: Serial unit "fitted to".** `AssetPicker siteId` = the unit's store site.
- [ ] **Step 4:** `cmx-web-build`, then `cmx-web`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): asset lists narrow by site and location`.

### Task 8: List filters, the screen test and the guard

**Files:**
- Modify:
  - `pages/work/WorkOrdersPage.tsx:214, 229–234`;
  - `pages/work/WorkRequestsPage.tsx:87–97` (filters and chips);
  - `pages/pm/PmPage.tsx:87–105`;
  - `pages/assets/AssetsPage.tsx:51–52, 129–132`;
  - `pages/planning/PlanningPage.tsx:40–55, 121`;
  - `pages/reports/ReportsPage.tsx:161–168`.
- Create `web/src/components/place/placeScreens.test.ts`.

**Interfaces:**
- Consumes `usePlaceFields` (mode `filter`) and Task 3's `locationId` parameters.

- [ ] **Step 1: Write the failing screen test** in `placeScreens.test.ts`. It reads the source files with `readFileSync`, as `alignment.test.ts` does.
  - `each form uses the shared place fields in form mode`:
    - `WorkOrderFormPage`, `WorkRequestsPage`, `PmScheduleFormPage` and `AssetFormPage` contain `PlacePicker` and `mode="form"`;
    - `AssetFormPage` contains `assetScope="site"`.
  - `each list filter uses the shared place fields in filter mode`: `WorkOrdersPage`, `WorkRequestsPage`, `PmPage`, `AssetsPage`, `PlanningPage` and `ReportsPage` contain `usePlaceFields(` and `mode: 'filter'`.
  - `no screen picks a place without the shared rules` (the guard). It scans every `.tsx` under `web/src` for a **named import** of the component: the regex `/import\s*(type\s*)?\{[^}]*\b(AssetPicker|LocationPicker)\b[^}]*\}/`. Importing `useHierarchy`, `locationOptions` or the `AssetOption` type from those modules is fine.
    - outside `components/place/`, only the allowlist `AssetParts.tsx`, `PmPage.tsx` (meters), `PartUnits.tsx` and `AssetListEditor.tsx` may import `AssetPicker`;
    - nothing outside `components/place/` may import `LocationPicker`;
    - the failure message names the file and says "use PlacePicker or usePlaceFields (0.29.5)".
- [ ] **Step 2:** `cmx-web placeScreens`. Expect FAIL.
- [ ] **Step 3: Convert each filter.** Each filter keeps its fields where they sit today (`usePlaceFields` returns separate nodes).
  - **Work orders:** site in the main row; location and asset in "More filters". A site change still clears `assigneeId`.
  - **Requests and PM:** add location and asset, plus chips for `locationId` and `assetId`.
  - **Assets:** site and location (`withAsset: false`).
  - **Planning board:** site and location; pass `locationId` to `/planning/board`.
  - **Reports:** site (when `has('siteId')`) and asset (when the report takes one), with `withLocation: false`.
  - **Clean-up:** delete the now-unused `LocationPicker` component from `components/LocationPicker.tsx`. Keep `useHierarchy` and `locationOptions` there, and keep `locationOptions.test.ts`.
- [ ] **Step 4:** `cmx-web placeScreens`, the whole `cmx-web` suite, then `cmx-web-build`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): list filters follow the tree; guard against bypassing it`.

### Task 9: Showing the place, on the web and the phone

**Files:**
- Create `web/src/components/place/placeText.ts` and `placeText.test.ts`.
- Modify:
  - `pages/work/WorkOrdersPage.tsx` (title column second line);
  - `server/FourC.Cmms.Api/Features/TechEndpoints.cs:281` (`/tech/places`);
  - `web/src/tech/types.ts` (`TechPlaces`);
  - `tech/JobPage.tsx:103`;
  - `tech/PlacePage.tsx:43`.
- Test: `TechTests.cs`.

**Interfaces — Produces:**
- `export function placeText(p: { siteName?: string | null; locationPath?: string | null; assetNumber?: string | null; assetName?: string | null }, opts: { withSite: boolean }): string`.
- `/tech/places` gains `sites: { id, name }[]`: the person's visible sites, or all sites when they have none. `TechPlaces.sites` is optional, because an older cached copy lacks it.

- [ ] **Step 1: Write the failing tests.**
  - `placeText.test.ts`, with `withSite: false`:
    - asset and location → `"AC-1 · Chiller · B1 › R1"`;
    - no asset → `"B1 › R1"`;
    - asset with no location → `"AC-1 · Chiller · Hotel"`;
    - nothing but the site → `"Hotel"`.
  - With `withSite: true`, the location part becomes `"Hotel › B1 › R1"`.
  - `TechTests.Places_include_site_names`: the response's `sites` has the site's id and name.
- [ ] **Step 2:** Run both. Expect FAIL.
- [ ] **Step 3: Implement.** The work-order detail page (`WorkOrderDetailPage.tsx:173–181`), the job card (`print/JobCardBody.tsx:53–55`) and the request print (`print/RequestBody.tsx:24–26`) already show site, location and asset. Leave them unchanged.
  - **Work-order list:** the second line uses `placeText(..., { withSite: false })` in place of "asset or location", then type, trade and cancel reason as today.
  - **Phone job and place pages:** show `placeText(..., { withSite: true })`, looking the site name up in `places.sites` by `job.siteId` or `asset.siteId`.
- [ ] **Step 4:** `cmx-web placeText`, `cmx-web tech`, `cmx-test "FullyQualifiedName~TechTests"`, `cmx-web-build`. Expect PASS.
- [ ] **Step 5:** Commit `feat(0.29.5): one place line, with the site on the phone`.

### Task 10: Docs, the visual check and the gate

**Files:**
- Modify `docs/SITES_AND_ACCESS.md`, `docs/TECHNICIAN_APP.md`, `CHANGELOG.md`.
- Screenshots go to Drive: `…/1000 CMX/CMX 0.29.5 hierarchy screenshots/`.

- [ ] **Step 1: Docs.**
  - `SITES_AND_ACCESS.md` gets a section "Picking a site, location and asset", covering:
    - the three rules;
    - sub-locations;
    - components;
    - what clears and why;
    - any order works;
    - the save check, and that old records keep saving.
  - `TECHNICIAN_APP.md`: the site now shows on jobs and scanned places.
  - `CHANGELOG.md`: a 0.29.5 entry in the project's style (for office users, for technicians, for CWorks: no database change). Say there that the client data import moves to 0.29.6.
- [ ] **Step 2: Local run.**
  - Run `cd .worktrees/hierarchy-0.29.5 && docker compose --env-file /Users/mohamedfahmy/Projects/CMMSX/.env -p cmmsx up -d --build app`. It uses the same SQL container with the imported organizations; no migration runs.
  - Open `http://localhost:8080` in the in-app browser (`preview_start` with that URL).
  - Sign in with the local test logins from `/Users/mohamedfahmy/Projects/CMMSX/.env`. Never print them.
- [ ] **Step 3: Visual check.** Walk every screen in the spec's section 7, in "KandilGlass (rounds)" and "MEG (rounds)":
  - work-order form and request modal: site → locations; location → assets; the 288-asset location pages with "Show more"; components indented 4 levels; picking an asset fills both; a site change clears with the note;
  - PM form (all four targets), asset form parent, asset move;
  - every list filter in section 7, and the planning board;
  - one report with an asset;
  - the phone job and place pages at 375 px width.

  Repeat the work-order form and the work-order list in Arabic. Save one screenshot per screen to the Drive folder. Note anything off in the ledger, fix it, and re-check.
- [ ] **Step 4: Gate.** Run `WT=… BRANCH=feature/hierarchy-0.29.5 /Users/mohamedfahmy/Projects/cmx-helpers/gate.sh`. It runs CI's exact Release build, the full server suite one class group at a time, the web build and tests, and the lint and security checks. Everything must be green.
- [ ] **Step 5:** Commit `docs(0.29.5): picking places, changelog`.

Release (`scripts/release.sh 0.29.5`), merging and pushing wait for the owner.
