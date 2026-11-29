# Code map — Control Room UI 0.29.3 (survey of web/src at a7ac2a1)

Paths relative to `web/src`.

## Theme, CSS, dark mode
- `theme.ts`: `brand` = Mantine default blue, `primaryColor:'brand'`, font Inter (never loaded), headings 650; Card withBorder/md/lg, Badge light/sm, Modal centered blur 2.
- `styles.css`: `@layer mantine, mantine-datatable;` `--app-bg`; `.clickable-row .tree-node .kpi-card .hover-card`; print rules (`.print-doc`, hide `.no-print`/AppShell header+navbar); RTL rules `.mirror-rtl`, `unicode-bidi: plaintext` on clamped text, datatable text-align right/left→end/start (asserted by alignment.test.ts — keep).
- `main.tsx`: layered CSS imports then styles.css; `DirectionProvider`; `MantineProvider theme defaultColorScheme="light"` (no custom manager; Mantine localStorage key `mantine-color-scheme-value`).
- Only colour-scheme toggle: `components/AppLayout.tsx` (L35, L102-104).
- Print routes (`App.tsx` L68-70) render outside AppLayout; `print/*Body.tsx` use deliberate `#000/#ccc` borders.
- CSP (`server/.../Infrastructure/SecurityHeaders.cs` L13): `font-src 'self' data:` → fonts must be bundled.
- `vite.config.ts` `techPrecache` lists every built file for the phone service worker → bundled fonts get precached (keep font weights few).

## Shells
- `components/AppLayout.tsx`: AppShell header 56, navbar 248 (breakpoint sm); sections L39-69 (Operations, Maintenance, Materials, Insights, Administration), headings L143, NavLink radius 8 L145-147, `isActive` most-specific L72-74; header: burger, favicon, app name, tenant, SiteSwitch, AlertBell, scheme toggle, avatar menu; offline Alert L155-162.
- `tech/TechApp.tsx` (same provider; routed from `App.tsx` L52): shell L104 `bg gray-0` (light-only); routes L108-119; Header L127-157 sticky `bg="white"`, online badge L145, queue Indicator, Full app link, sign out; BottomNav L159-176 fixed white, active `blue-6`/`c='blue'` L171; MyJobsPage L212 (groups overdue/today/week/later); SyncPage L259 (state badges L292). No tech CSS file.
- `pages/AuthPages.tsx`: `AuthFrame` L12-27 gradient brand-0→gray-0 (light-only), Paper shadow sm; Login L129, Register L230, ConfirmEmail L94, CheckEmail L80.

## Badges and colour maps (Mantine colour names)
- `components/WorkBadges.tsx`: woColor L7, prColor L8, prIcon L9, wrColor L10; exports `woStatusColors` (unused), `priorityColors` (used by `planning/PlanningPage.tsx` L16/230 for card `borderInlineStart`). PriorityBadge uses `listColorOf('priority')`.
- `components/Badges.tsx`: asset statusColor L7, critColor L8 via `listColorOf`; `statusColors` used by `home/DashboardSections.tsx` L131 donut as `${c}.6`.
- `components/InventoryBadges.tsx` (`poStatusColors`, `txColor`), `components/SlaBadge.tsx` (`SlaText` via `sla.ts` `slaColor`), `AccessWindowsEditor.tsx` L52-55 `StoppedBadge` red outline IconHandStop.
- Org custom colours: `components/listLabels.ts` (`LIST_PALETTE`, `listColor`, `listColorOf`) for workType, priority, assetStatus, criticality.
- Other colour helpers (tests assert their Mantine names — keep return values unless deliberately retoned and the test updated): `sla.ts`, `measure.ts levelColor`, `diagnosis.ts`, `contracts/contracts.ts`, `purchasing/purchaseRequests.ts`, `inventory/units.ts`, `reports/reportCells.ts`, `settings/apiKeys.ts`, `settings/aiUsage.ts`, `home/cards.ts TILE_COLORS`, `AuditTimeline`/`ActivityLog sourceColor`, ImportSettings, NotificationSettings, AiUsageSettings.
- Inline Active/Inactive `teal/gray` badges in ~12 places (LookupTable 47, CalendarsTab 62, TemplatePage 80, MeasurementPointsTab 85, PmScheduleFormPage 164, PmPage 77/145, RequestTypesSettings 62, SettingsPage 297/442, InventoryPage 198, PeoplePage 89/182).

## Lists
- `components/list/`: ListTools (columns, views, export 10k), FilterChips (Mantine Pill), BulkBar (`brand-light` card, max 500), useListParams (URL state), useListColumns, apiQueries (`WO_TABS`, `WO_VIEWS`).
- DataTable pages: assets, contracts, inventory, locations, people, planning/Availability, pm, purchasing, reports, settings (many), work (WorkOrders, WorkRequests, WorkGroups), LookupTable.
- `pages/work/WorkOrdersPage.tsx`: header+New; filter Card L177-228 (view segment, search, site, priority, type, trade, More filters collapse, clear, ListTools, FilterChips); status Tabs L230-238 with counts; BulkBar L239-250; DataTable L252-262 `onRowClick → navigate`.

## Home
- `HomePage.tsx` → `homeChoice()` (`cards.ts`): classic (`ClassicDashboard`), role (greeting + `Counters` + `RoleHome` in HomeCards), empty.
- `DashboardSections.tsx` (`GET /dashboard`; types `api/types.ts` L181, `WorkDashboard` L314): Kpi L18, WorkSummary L40, WorkBySite L54, UrgentWork L88, AssetSummary L110, AssetsByStatus donut L125, AssetsByCategory bar L144, AssetsBySite, WarrantySoon, RecentAssets.
- `/dashboard` fields: work{open, overdue, late, dueSoon, responseLate, completedLast30, completedFrom, requestsAwaiting, byStatus, byPriority, urgent[]{id, number, title, priority, status, dueDate, assetNumber}}, totals{sites, locations, assets, criticalAssets, underRepair, warrantyExpiring90, assetValue, assetsDown}, byStatus, byCriticality, byCategory, bySite, bySiteWork[{siteId, name, open, late, completedLast30, requestsWaiting}] (only when >1 site), warrantyExpiring, recentAssets.
- Not in /dashboard: PM compliance, MTTR, planned vs completed (exist only as reports `pm-compliance`, `reliability`, `wo-throughput` via `GET /reports/{key}`).

## Work order detail
- `pages/work/WorkOrderDetailPage.tsx` (577): `GET /work-orders/:id` → `WorkOrderDetail` (types L236): asset{status, criticality…}, assetDownSince, downtime, onlyWhenStopped, accessWindows, parts[], plannedParts[], costCentrePath, request{number…}, estimatedHours, planned, totals, sla, isOverdue, allowedTransitions. Header L96-122, tabs L128-273, signature bg `#fff` L203.

## Charts
- `@mantine/charts` only; `components/chartDirection.ts` (RTL axes). Uses: DashboardSections L131/L151, ReportsPage L190-198 (`PALETTE` L30, `CATEGORY_COLOR` L29, `PLAN_COLORS` L230), AssetCosts L34-36, AssetMeasurements L50, AiUsageSettings L72-74.

## Technician
- `tech/JobPage.tsx`: back L71, header card L72-86, alerts L87-94, inline action row L104-108 (Start/Hold/Complete teal), Checklist L111, StopCard/JobParts/JobUnits/JobActions L114-117, hours/photos/comments cards, HoursModal L169, HoldModal L206, CompleteSheet L222.
- `tech/Checklist.tsx`: PhoneStep L62, levels via `levelColor`, AnswerButtons for Check steps.
- `components/AnswerButtons.tsx`: Ok teal / NotOk red / NA gray, `aria-pressed` (tests rely on it).
- `tech/JobExtras.tsx`: StopCard L18, JobActions L49, NewWorkOrderPage L100. SignaturePad stroke `#111`.

## Hardcoded colours
- Hex: theme.ts, PrintLayoutEditor (preview), SettingsPage/LookupTable default `#228be6`, print bodies, LabelsPage, SignaturePad, ScanPage, WorkOrderDetailPage L203, index.html theme-color.
- `color="blue"` Alerts: AnonymiseModal 43, TechApp 307, JobPage 324, ImportSettings 147, DashboardSections 44, RequestLoop 99, WorkOrderDetailPage 517, BudgetsPage 77, ReportsPage 171.
- Light-only surfaces: TechApp L104/L139/L168, AuthPages L15.

## Tests to watch
- `alignment.test.ts` (physical props/styles; datatable rules), `locales/locales.test.ts` (every en key in ar, same placeholders), colour-name tests listed above, SSR render tests via `test/render.tsx` (`renderHtml` with a plain MantineProvider; `pressed()` reads aria-pressed).

## i18n
- en.json 3421 lines / ar.json 3569; 95 top-level keys; Arabic plurals `_zero _one _two _few _many _other` (e.g. `pm.generated_*`).
