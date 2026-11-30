# CMX 0.29.5: site, location and asset pickers (design)

**Approved by the owner on 30 Nov 2026** ("Accept all as proposed": Q1–Q6 as recommended, approach A, version 0.29.5 with the client data import moving to 0.29.6). Based on `main` at `aac1281` (v0.29.4, live). Build plan: `docs/superpowers/plans/2026-11-30-hierarchy-pickers-0.29.5.md`.

---

## 1. What you asked for (my understanding)

Wherever CMX asks for a site, a location and an asset together, the three should behave as one linked group:

1. **Pick a site:** the location list shows only that site's locations.
2. **Pick a location:** the asset list shows only the assets at that location.
3. **Pick an asset:** CMX shows (and fills in) the location and site the asset is at.

This applies to work requests and work orders first. It also applies everywhere else these fields appear together: list filters, PM schedules, purchasing, the planning board, reports and the technician (phone) view. The reason is that today people can pick combinations that don't belong together, and only find out when saving (or never).

You parked 0.29.5 (client data import) to fix this first. **My proposal:** this becomes **0.29.5**, and the import moves to **0.29.6**. Tell me if you'd rather number it differently.

---

## 2. What CMX does today

| Rule | Where it already works | Where it breaks |
|---|---|---|
| 1. Site → its locations | Every form's location list. Work-order and asset list filters. | Mostly works. The location box stays greyed out until a site is picked. |
| 2. Location → its assets | **Nowhere.** The asset list never looks at the location. | Work-order form, request form and PM form: the asset list shows **every site's** assets. It doesn't filter by site either. |
| 3. Asset → its location and site | When saving a work order or request with no location, the server copies the asset's location. A request opened from an asset page starts with both filled in. | On the work-order, request and PM forms, picking an asset fills nothing. An asset from another site is refused only at save ("Asset must belong to the selected site"). On the asset form, picking a parent asset fills nothing, and the server never checks that the parent is at the same site. |

Three more things the plan has to handle:

- **No server check of asset against location.** The server checks that the location is in the site and the asset is in the site. It never checks that the asset is at the chosen location. This is true for work orders, requests and PM schedules.
- **The asset list only returns 30 assets.** `/assets/lookup` stops at 30, sorted by number. In the imported KandilGlass data one location has **288 assets**, so browsing it in today's picker can't work.
- **Real data shape** (imported 4CSQL clients in the local Docker stack):
  - Location trees are two levels deep: a top place and the places under it.
  - A few assets sit on the upper level (MEG: 3).
  - **KandilGlass: 1,244 of 1,592 assets are components** (child assets), nested up to 4 levels.
  - Only one component (in MEG) is at a different location from its parent. None are at a different site.
  - **Old work already breaks rule 2.** Thousands of imported work orders have an asset that isn't at the work order's location: MEG 3,772, EGA 236, KandilGlass 128. Most are probably assets that moved later.

---

## 3. Open questions, with my recommendation for each

Please confirm or change each one. These are the decisions that change what gets built.

**Q1. Does a location include the places under it?**
My recommendation: **yes.** Picking "Building A" offers every asset in Building A and in its rooms. Each asset shows its room (for example "Building A › Room 3"), so you can tell them apart.
Why:
- The work-order and asset list filters already work this way.
- DimoMaint's filters work this way ("with children").
- Maximo's exact-location-only lookup is a known pain point there.

**Q2. Do child assets show under their parent?**
My recommendation: **yes.**
- Components appear indented under their parent.
- Typing a component's number still finds it, and shows its parent above it.
- Components can be picked. Work is often on a gearbox inside a line.
- Each asset is placed by its own location. The data says parent and component almost always share one.
- **Also proposed:** the work-order and PM list filter "Asset = Line 1" should include components at every level. Today it goes one level down only.

**Q3. What happens to a chosen location or asset when the site changes?**
My recommendation:
- **Site changes:** the location and asset are cleared, with a short note under the fields ("Cleared: not at this site"). Never silently.
- **Location changes:** the asset stays if it is at the new location (or below it). Otherwise it is cleared with the same note.
- Every form behaves the same way. Today the work-order, request and PM forms each do it slightly differently.

**Q4. Does picking a location first fill in the site?**
My recommendation: **yes. Any order works.**
- The location box works before a site is chosen. It searches all your sites and shows "Site › Building › Room". Picking one fills the site.
- The asset box works the same way. Picking an asset fills the site and location (your rule 3).
- Picking a site first narrows both (your rules 1 and 2).
- If you only see one site, or the site switch at the top is set to one site, the site starts filled in.

**Q5. How do people limited to some sites or parts of the tree fit in (0.9.0 access rules, docs/SITES_AND_ACCESS.md)?**
My recommendation: **no new rules.**
- The pickers only offer what the person may see. The server already filters every list by their access.
- People limited to parts of the tree see only their branches.
- They still must give a location or an asset, as today. An asset alone is enough because it brings its location, and the new fill-in makes this easier.
- Tests will cover a site-limited and a branch-limited person.

**Q6. What about old records that already break the rule?**
My recommendation:
- The new save check ("the asset must be at this location or below it") applies **when creating**, and **when an edit changes the site, location or asset**.
- Editing anything else on an old work order (status, notes, labour) keeps working.
- We don't rewrite history.
- The data import isn't blocked by this check.

---

## 4. How DimoMaint and IBM Maximo do it: what to copy, what to avoid

**IBM Maximo (Manage):**

- **Copy:** entering an asset fills the work order's location. If both are filled and differ, the asset wins as the more specific value (FIU Maximo 7 training guide, p. 54).
- **Copy:** lookups only offer the record's site. Users see their own sites' records (FIU asset guide, p. 5).
- **Copy, later:** the "Drilldown" window. You browse the location tree, switch to the Assets tab, and expand child assets with (+) (IBM docs, "Navigation in location and asset hierarchies"). This is a good "Browse" button for a later release.
- **Copy:** a warning when an asset that was already set gets changed.
- **Avoid:** auto-filling the asset when a location is picked and has exactly one asset. Maximo does this, and enough clients dislike it that consultants publish scripts to switch it off (Bruno Portaluri, MaximoDev, 2018). There is no built-in switch.
- **Avoid:** an asset lookup that only matches the exact location. Finding assets in sub-locations then needs custom queries.

**DimoMaint MX:**

- **Copy:** one tree from site down to equipment, and list filters "with children".
- **Copy:** create a request or work order straight from a tree node.
- **Copy:** "tree partitions" to limit users. CMX already has this as branch limits (0.9.0).
- **Avoid:** silent changes and delayed results. Our 22 Nov hands-on test showed both. Every clear or fill in CMX should be visible at once.
- **Caveat:** I could not re-open DimoMaint's forms today, because the partner demo needs your sign-in. These points come from the 19–22 Nov reviews and public pages. If you sign in to the partner demo, I can check its request and work-order forms hands-on (read-only, no new records).

---

## 5. Ways to build it

**A. One shared "place" field group. Recommended.**
- Site, location and asset become one linked component, used by every form and filter.
- The server's asset lookup learns about locations and sub-locations, returns place names, and stops capping at 30.
- One server check covers every save.
- Pros: one place to get right, one set of tests, every screen behaves the same.
- Cons: touches about 15 screens, but each change is small.

**B. Patch each screen.**
- Pass the location to the asset box and wire the fill-ins page by page.
- Pros: a smaller change per page.
- Cons: the same logic gets copied about 10 times, and the next new screen will forget it. That is how the work-order form ended up without even the site filter.

**C. Tree browser as the main picker (Maximo/DimoMaint style).**
- Pros: good for browsing.
- Cons: slow for typing a known asset number, and poor on small screens.
- Better as an extra "Browse" button on top of A, in a later release.

---

## 6. The design, if you accept approach A and the recommendations above

**Server**

- `GET /assets/lookup`:
  - gains `locationId`, which includes sub-locations;
  - returns each asset's site name, location path, parent and depth;
  - when nothing is typed, returns assets in tree order (parents, then their components);
  - pages with "show more" instead of stopping at 30;
  - a search still matches number, name and serial, and brings each hit's parent chain for context.
- One shared check, `Places.CheckAsync`, used by:
  - work orders, requests and PM schedules;
  - the phone's offline `request.create` (TechActions);
  - API-key callers, since they use the same endpoints.

  It enforces:
  - the location is in the site;
  - the asset is in the site;
  - **the asset is at the location or below it** (new);
  - the edit-only rule from Q6.
- Asset form:
  - a parent asset must be at the same site (new);
  - picking a parent fills an empty site and location.
- Work-order and PM list filter "asset" includes components at every level (today: one level).

**Web**

- A new `PlacePicker` (site + location + asset) replaces today's `LocationPicker` + `AssetPicker` pairs.
- It has two modes:
  - **form:** required fields and the access rules;
  - **filter:** all optional, kept in the address bar.
- All the rules (narrowing, filling, clearing with a note) live in one plain function, `placeChange(...)`, which can be tested without the screen.
- It uses the organization's own words for Site/Location/Asset (the renamable terms) and works in Arabic (right-to-left).
- A **place line** shows "Site › Building › Room · Asset (parent › component)" the same way everywhere a record shows its place: work order, request and PM pages, list rows, print, and the phone.

**Phone (technician view)**

- The phone has no free site/location/asset picker. Requests start from a scanned asset or location, so rules 1 and 2 don't arise there.
- Changes:
  - the job and scanned-place pages show the **site** too (today they show only the asset and location path);
  - a request raised offline goes through the same server check.

---

## 7. Every screen and component affected

Paths are relative to `~/Projects/CMMSX`.

**Shared pieces**

| Piece | File | Today | Change |
|---|---|---|---|
| Site + location picker | `web/src/components/LocationPicker.tsx` | Site, then that site's locations (path labels, Arabic search) | Becomes part of `PlacePicker`; `locationOptions()` is kept |
| Asset picker | `web/src/components/AssetPicker.tsx` | Search; optional `siteId`; no location; 30 results | Becomes part of `PlacePicker`; location-aware, tree order, paged |
| Several-assets editor | `web/src/components/AssetListEditor.tsx` | PM rounds and measurement points; site only | Uses the new lookup (site + optional location) |
| Location tree | `web/src/components/LocationTree.tsx` | Home card, locations page | Unchanged now; reused later for "Browse" |
| Asset lookup | `server/FourC.Cmms.Api/Features/AssetEndpoints.cs:90` | `search`, `excludeId`, `siteId`; `Take(30)` | Add `locationId` (with sub-locations), place names, parent/depth, paging |
| Asset list filter | `AssetEndpoints.cs:358` (`FilterAsync`) | Location includes sub-locations by default | Pin with a test; share the sub-location query |
| Asset save rules | `AssetEndpoints.cs:460` | Location in site; parent cycle check | Parent must be at the same site |
| Hierarchy | `server/.../LocationEndpoints.cs` `/locations/hierarchy` | Sites + locations for pickers | Unchanged |
| Work-order rules | `WorkOrderEndpoints.cs:869` (`ValidateAsync`), `:902` | Location in site, asset in site; blank location copied from the asset | Shared place check; edit-only rule |
| Work-order list filters | `WorkOrderEndpoints.cs:778–783` | Location with sub-locations; asset one level down | Asset at all levels |
| Request rules | `WorkRequestEndpoints.cs:345`, `:306` | Same as work orders | Shared place check |
| PM rules | `PmEndpoints.cs:793–827`, list filter `:94` | Location in site, asset in site, round assets in site | Shared place check; asset filter at all levels |
| Phone request | `TechActions.cs:440/456` | Site taken from the asset or location | Shared place check |
| Phone places | `TechEndpoints.cs:281` `/tech/places` | Assets, locations, paths | Add site name (or site list) for the place line |
| Access rule | `server/.../Infrastructure/Access.cs:49` `RequireLocation` | Branch-limited people must give a location or an asset | Unchanged; used inside the shared check |

**Forms (picking)**

| Screen | File | Today | Change |
|---|---|---|---|
| Work order new/edit | `web/src/pages/work/WorkOrderFormPage.tsx:174–177` | Asset list = every site, no fill-in | `PlacePicker` (form) |
| Request (web modal) | `web/src/pages/work/WorkRequestsPage.tsx:170–173` | Same | `PlacePicker` (form) |
| PM schedule | `web/src/pages/pm/PmScheduleFormPage.tsx:206–208` | Asset list = every site; rounds by site | `PlacePicker`; rounds editor narrowed by location when one is set |
| Asset new/edit (parent) | `web/src/pages/assets/AssetFormPage.tsx:159–161` | Parent from any site; no fill-in | Parent narrowed to the site; picking a parent fills site/location |
| Asset move | `web/src/pages/assets/AssetDetailPage.tsx:294` | Site + location | Same picker, no asset part |
| Meters | `web/src/pages/pm/PmPage.tsx:296` | Asset from any site | Asset part of `PlacePicker` (no change in meaning) |
| Measurement points | `web/src/pages/pm/MeasurementPointsTab.tsx:117` | `siteId={null}` | Optional site/location narrowing |
| Contract assets | `web/src/pages/contracts/ContractFormPage.tsx:122` | Site only | Optional location narrowing |
| Asset groups | `web/src/pages/settings/AssetGroupsSettings.tsx:107` | Group's site | Optional location narrowing |
| Serial unit "fitted to" | `web/src/pages/inventory/PartUnits.tsx:153` | Any asset | Narrow to the store's site |
| Copy spare parts from | `web/src/pages/assets/AssetParts.tsx:104` | Any asset | No change (copying across sites is intended) |
| Stock transaction place | `web/src/components/StockTxModal.tsx:71` | "Site › path" across sites | No change (already correct) |
| Location parent | `web/src/pages/locations/LocationForms.tsx:143` | Site-scoped | No change |
| Purchase request / PO | `web/src/pages/purchasing/RequestFormPage.tsx`, `PoFormPage.tsx` | Site only; lines link to parts and work orders | No change (no asset box on screen; server line check exists, `PurchaseRequestEndpoints.cs:418–420`) |

**Filters (lists)**

| Screen | File | Today | Change |
|---|---|---|---|
| Work orders | `web/src/pages/work/WorkOrdersPage.tsx:214, 229–234` | Site clears location/asset; asset narrowed by site only | `PlacePicker` (filter): asset narrowed by location |
| Assets | `web/src/pages/assets/AssetsPage.tsx:129–132` | Site + location | Same picker (no asset part) |
| Requests | `web/src/pages/work/WorkRequestsPage.tsx:97` | Site only | Add location + asset (the server already accepts asset) |
| PM schedules | `web/src/pages/pm/PmPage.tsx:105` | Site only | Add location + asset (the server already accepts asset) |
| Planning board | `web/src/pages/planning/PlanningPage.tsx:121` | Site only | Add location (narrows jobs and rows) |
| Reports | `web/src/pages/reports/ReportsPage.tsx:161–168` | Site box, separate asset box (not tied to the site) | Asset narrowed by the site; site filled from the asset |
| PM generate / forecast, purchase requests list | `PmPage.tsx:180/224`, `purchasing/RequestsTab.tsx:115` | Site only | No change |

**Shown together (display)**

| Screen | File | Change |
|---|---|---|
| Work-order list row | `WorkOrdersPage.tsx` (title column) | Place line (asset with its location, not "asset or location") |
| Work order / request / PM detail and print | `WorkOrderDetailPage.tsx:175`, `RequestPrintPage.tsx`, `WorkOrderPrintPage.tsx` | Same place line |
| Phone job | `web/src/tech/JobPage.tsx:97–103` | Add site |
| Phone scanned place | `web/src/tech/PlacePage.tsx:41–43` | Add site |

Settings screens that scope by site or location (cost centres, print layouts, purchasing settings, people) were checked. They don't pick an asset, so they don't change.

---

## 8. How each rule gets pinned, and how we know it works

**Server tests** (xUnit, `server/FourC.Cmms.Tests`, new `PlaceRulesTests.cs` plus additions to existing files)

- Lookup with a location:
  - returns assets at the location and below it;
  - never returns sibling places or other sites;
  - returns components with their parent;
  - pages past 30.
- Lookup for a site-limited person never returns other sites. For a branch-limited person it returns only their branch.
- Work order:
  - create with an asset outside the location → refused, on the asset field;
  - asset below the location → saved;
  - asset only → site and location filled from it;
  - asset at another site → refused (already refused today; now pinned).
- Old work order with a mismatched asset:
  - editing only the title → saved;
  - changing the location to one that doesn't hold the asset → refused.
- The same cases for requests, PM schedules and the phone's offline request.
- An asset whose parent is at another site → refused.
- Work-order and PM list "asset" filter includes grandchild components. The "location" filter includes sub-locations (pinned).

**Web tests** (Vitest, `web/src`)

- `placeChange` rules, one test per rule and per clear:
  - a site narrows the locations;
  - a location narrows the assets;
  - an asset fills the location and site;
  - a location fills the site;
  - a site change clears, with a note;
  - a location change keeps an asset that is below it;
  - a single-site person starts with the site filled.
- `PlacePicker` component tests with a mocked API:
  - the asset request carries `locationId`;
  - picking an asset fills both fields;
  - the clear note appears;
  - Arabic labels and right-to-left order work.
- One test per screen that it uses `PlacePicker` in the right mode with the right values: work-order form, request modal, PM form, asset form, work-order/request/PM list filters, reports, planning board.
- Phone: the job and place pages show the site.
- **Guard test:** fails if a page imports the old pickers directly instead of `PlacePicker`, so a future screen can't skip the rules. This is the same idea as 0.29.1's guard test.

**Guarantees**

1. **The server check is the backstop.** Even an API key, an old phone or a stale browser tab can't save an asset that isn't at the location.
2. **A visual check in the in-app browser** against a local Docker run with the imported KandilGlass and MEG data, as for 0.29.4:
   - every screen in section 7 is walked through;
   - in English and Arabic, at desktop and phone width;
   - screenshots go to Drive, "CMX 0.29.5 hierarchy screenshots/".
   - KandilGlass's 288-asset location and 4-level components are the stress case.
3. **CI's exact release build** runs before release, plus the full server suite. The tests are run one at a time, because the SQL container runs out of memory under the parallel run.
4. **A 10-minute checklist for you** to repeat the key flows yourself before going live.

---

## 9. Shape of the work

- **Size:** medium. Roughly:
  - server lookup and check: 1 task;
  - `PlacePicker` and `placeChange`: 1 task;
  - forms: 2 tasks;
  - filters: 1 task;
  - place line and phone: 1 task;
  - tests and guard: alongside each task;
  - visual check: 1 task.
- **Where:** a new worktree `.worktrees/hierarchy-0.29.5` on its own branch. The test helpers get `WT`/`BRANCH` set to it (they still point at the removed console worktree).
- **Not in this release:**
  - a tree "Browse" button (Maximo drilldown style);
  - moving open work orders when an asset is moved (Maximo does this);
  - asset boxes on purchase-request lines.
- **Nothing is pushed, merged or released** without your OK.

## 10. What I need from you

1. Confirm or change Q1–Q6.
2. Approach A (recommended), B or C.
3. The version number: 0.29.5 for this, with the import moving to 0.29.6?

After that I'll write the build plan, step by step with the tests, for your go-ahead.

---

Sources for section 4:
- FIU Maximo 7 Work Management training guide, p. 54: https://facilities.fiu.edu/Documents/MaximoManuals/Maximo7WorkManagementPMLaborReporting.pdf
- FIU Maximo 7 Asset Fundamentals guide, pp. 5, 21–22, 25: https://facilities.fiu.edu/Documents/MaximoManuals/Maximo7AssetFundamentals.pdf
- IBM Docs, "Navigation in location and asset hierarchies" (Drilldown): https://www.ibm.com/docs/en/mam/7.6.1?topic=searching-navigation-in-location-asset-hierarchies
- Bruno Portaluri, "Disable automatic asset/location population": https://bportaluri.com/2018/08/disable-automatic-asset-location.html
- Maximo `WO` class (updateForMovedAsset): https://bportaluri.com/wp-content/MaximoJavaDocs76/psdi/app/workorder/WO.html
- DimoMaint: CMX's DimoMaint reviews of 19–22 Nov 2026 (Drive "00 Development/DimoMaint Improvements"), and https://www.lafabriquedunet.fr/logiciel/dimomaint
