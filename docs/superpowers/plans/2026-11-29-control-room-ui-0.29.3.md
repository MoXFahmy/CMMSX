# Control Room UI 0.29.3 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Restyle the whole CMX web app and technician phone view in the owner-approved "Control Room" look (tokens, IBM Plex fonts, graphite rail, icon status chips, night-shift dark mode, Arabic parity) and rebuild the manager overview, work-order list (toolbar + side panel) and phone job screen layouts — with no feature, route, permission or data change.

**Architecture:** Visual change flows from one place: a token CSS file (light + dark CSS variables), the Mantine theme (colours, fonts, radii, component defaults) and a handful of shared components (`StatusChip`, `CodeText`, rail, KPI tile, side panel). Pages adopt them by swapping imports, not by inline colours. Only three screens get a new layout: Dashboard (`pages/home`), `WorkOrdersPage`, technician `JobPage`.

**Tech Stack:** React 19, Mantine 8 (+ mantine-datatable, @mantine/charts/recharts), react-query, i18next, Vitest; fonts from `@fontsource/*` bundled by Vite.

**Spec:** `docs/superpowers/specs/2026-11-29-control-room-ui-0.29.3-design.md` (and the Drive brief + mock-ups it names:
`/Users/mohamedfahmy/Library/CloudStorage/GoogleDrive-engfahmy@gmail.com/My Drive/01 CMMS/1000 CMX/CMX UI proposal (Control Room)/` — README.md and `*.dc.html`; read the mock-up for your screen before building it).

Code map: `docs/superpowers/plans/2026-11-29-control-room-ui-0.29.3-code-map.md`.

## Global Constraints

- No new features, routes, permissions, API endpoints, server changes or data. Every existing control, filter, bulk action and link stays reachable.
- Restyle via `web/src/theme.ts`, `web/src/tokens.css` (new), `web/src/styles.css` and shared components — no page-level hex colours (use `var(--cmx-…)` or theme colour names).
- Token values verbatim from the spec "Tokens" section (light and dark). Action blue `#1F5BD8` (dark `#5B8DEF`) is never used for a status.
- Every status chip shows an icon + word; the status palette and icons are: stopped/overdue red triangle, warning/high orange, caution/due yellow clock, running teal play, done green check, waiting neutral pause, open outline ring.
- Fonts: `@fontsource/ibm-plex-sans`, `@fontsource/ibm-plex-sans-arabic`, `@fontsource/ibm-plex-mono`, weights 400/500/600 only, imported from `main.tsx` (no CDN, no `<link>` to other hosts).
- Codes (work-order, request, asset, part, PO numbers; readings) use `CodeText` / class `cmx-code` (IBM Plex Mono, `font-variant-numeric: tabular-nums`).
- Corners: controls 4 px, panels 6 px; 1 px lines; no shadows heavier than `var(--mantine-shadow-xs)`.
- Phone screens: touch targets ≥ 48 px; title 22/28, body 15 px.
- `web/src/alignment.test.ts` stays green: no `ta="right"`/`"left"`, no `ml/mr/pl/pr` props, no `borderLeft/borderRight`, no `marginLeft/Right`, `paddingLeft/Right`, `left:/right:` physical styles — use `ta="end"`, `ms/me/ps/pe`, `borderInlineStart`, `insetInlineStart`.
- Every new user-facing text has keys in BOTH `web/src/locales/en.json` and `web/src/locales/ar.json`; Arabic plural keys need `_zero _one _two _few _many _other`.
- Run web tests with `/Users/mohamedfahmy/Projects/cmx-helpers/cmx-web [filter]` (Docker; there is no local node). Type-check/build with `/Users/mohamedfahmy/Projects/cmx-helpers/cmx-web-build` (builds the COMMITTED branch — commit first). Never run two Docker test helpers at once.
- Commit messages: `feat(0.29.3): …` / `fix(0.29.3): …`, ending with the line `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Do not touch `server/` (except nothing), `mobile/` native code, AWS/CI files, or other worktrees.

## Planning rulings

- P1 Dark mode: Mantine's own colour-scheme manager (localStorage `mantine-color-scheme-value`) stays; default light. The phone view gets a sun/moon button in its header (night shift), same storage.
- P2 Mantine's `dark` tuple is replaced by the night palette so every Mantine component turns night-shift without page code; `gray` tuple becomes the cool grey ramp from the tokens.
- P3 Organization custom list colours (Settings › Lists, `listColorOf`) still win: a chip whose value has a custom colour shows that colour (Mantine light variant) with the tone's icon; values with the default colour use the Control Room tone.
- P4 Status tones: WO Open→open, InProgress→running, OnHold→waiting, Completed→done, Closed→done (muted), Cancelled→neutral (no icon colour, "x" icon); priority Urgent→stopped, High→warning, Medium→neutral, Low→neutral; request New→open, Approved→done, Rejected→stopped, Cancelled/Closed→neutral; asset Active→running, UnderRepair→warning, Inactive/InStorage→neutral, Disposed→neutral; criticality Critical→stopped, High→warning, Medium/Low→neutral; SLA late→stopped, due soon→caution.
- P5 Work-order list: on screens ≥ 1200 px wide a row click selects the row and opens the side panel; the number link and the panel's "Open full page" go to the full page. Below 1200 px a row click opens the full page as today.
- P6 Overview KPI tiles use existing `/dashboard` fields only: Open work orders (sub: N late), Late, Completed · 30 days, Requests waiting (or Assets down when the viewer can't see requests — keep whatever the current WorkSummary shows). No targets, PM compliance or MTTR (not in `/dashboard`) — follow-up. "Planned vs completed · 8 weeks" has no data source → left out, follow-up. "Needs attention" = `work.urgent`, late first, each with its next action (Open). Work by site = `bySiteWork`.
- P7 Side panel content: from the existing `GET /work-orders/{id}` detail only (asset, location, status/hold, priority, due/SLA, downtime if the detail carries it, planned parts if present, cost centre, request link). "Last failure N days ago" is not in the data → follow-up.
- P8 Collapsed rail: icon-only rail (64 px) with tooltips, toggle at the rail foot, remembered in localStorage `cmx.rail.collapsed`; on mobile the burger drawer shows the full rail.
- P9 Print pages keep their structure and stay black-on-white; they only pick up the new fonts.
- P10 Helper functions that return Mantine colour names and have tests asserting them (`sla.ts`, `measure.ts`, `diagnosis.ts`, `reportCells.ts`, `apiKeys.ts`, `aiUsage.ts`, `purchaseRequests.ts`, `contracts.ts`, `home/cards.ts`) keep their return values; the Mantine colour tuples they name (`red`, `orange`, `yellow`, `teal`, `green`, `blue`, `gray`) are re-tuned in the theme to the Control Room tones (red→stopped, orange→warning, yellow→caution, teal/cyan→running, green→done, blue→action), so they change look without code changes.
- P11 Light-only surfaces (`tech/TechApp.tsx` shell/header/bottom nav, `AuthPages.tsx` gradient, signature pad backgrounds) switch to token variables so night shift works on the phone and sign-in.

## Review Focus

1. Dark mode on every restyled screen: text on panel/canvas must stay readable (no light-on-light chips, no white cards on the night canvas). → Task 1 test asserts the dark tuple; Task 7 sweeps hardcoded colours.
2. Arabic RTL: rail on the right, chips' icons before text in reading order, side panel opens from the inline-end edge, numbers/codes stay LTR inside RTL text (`dir="ltr"` / `unicode-bidi: isolate` on `CodeText`). → Task 3 test on `CodeText`.
3. Long values (long asset names, long site names, 6-digit counts) must truncate, not break the dense table, tiles or rail. → Task 4/5 use `lineClamp`/`truncate`.
4. Narrow phones (360 px): the job screen's bottom bar must not cover the last step or the keyboard input; content gets bottom padding equal to the bar height. → Task 6 test on `primaryJobAction` + CSS padding.
5. Users without permissions (no dashboard view, no WO edit): no new button may appear that the server refuses; the side panel's actions follow the same `can(P.…)` checks as the full page. → Task 4 test.

---

### Task 1: Tokens, fonts, theme and night-shift palette

**Files:**
- Create: `web/src/tokens.css`, `web/src/theme.test.ts`
- Modify: `web/package.json`, `web/package-lock.json` (add the three `@fontsource` packages), `web/src/main.tsx` (import fonts + tokens.css before styles.css), `web/src/theme.ts`, `web/src/styles.css`, `web/index.html` (`theme-color` → `#161B22`)

**Interfaces:**
- Produces: CSS variables on `:root` and `[data-mantine-color-scheme='dark']`: `--cmx-canvas --cmx-panel --cmx-panel-alt --cmx-line --cmx-line-row --cmx-control-border --cmx-ink --cmx-ink-2 --cmx-label --cmx-rail --cmx-rail-active --cmx-rail-text --cmx-rail-heading --cmx-action --cmx-action-hover --cmx-on-action --cmx-selected` and per tone `--cmx-<tone>` (strong colour), `--cmx-<tone>-bg`, `--cmx-<tone>-fg` for tones `stopped warning caution running done waiting open neutral`; `--cmx-hazard` (the gradient); `--cmx-font-mono`.
- Produces: `theme` with `primaryColor: 'action'`, colour tuples `action` (index 6 = `#1F5BD8`, 7 = `#1949B0`), `gray` (cool ramp ending `#14191F`), `dark` (night palette: index 7 = `#0E1217` body, 6 = `#161C23`, 4 = `#29323D`, 0 = `#E6EBF0`), `fontFamily` starting `"IBM Plex Sans", "IBM Plex Sans Arabic"`, `fontFamilyMonospace` starting `"IBM Plex Mono"`, `defaultRadius: 4`, `radius.md = 6px`, headings 600; colour tuples `red`, `orange`, `yellow`, `teal`, `cyan`, `green` re-tuned so index 6 is the tone strong colour (red `#C42B1C`, orange `#D9650F`, yellow `#F2C200` with dark text via `autoContrast`, teal/cyan `#0B7A8F`, green `#1E7B3A`) and the light variant matches the chip bg (ruling P10); component defaults (Card/Paper: border, radius 6, no shadow; Button/Input radius 4; Badge radius 4; Table header uppercase 11–12 px label colour; DataTable header via CSS).
- Produces: classes `.cmx-code` (mono + tabular-nums + `unicode-bidi: isolate`), `.cmx-label` (11–12 px 600 uppercase +0.08em label colour), `.cmx-hazard` (band).

- [ ] **Step 1: Write `theme.test.ts`** — asserts `theme.colors.red[6] === '#C42B1C'`, `theme.colors.teal[6] === '#0B7A8F'`, `theme.primaryColor === 'action'`, `theme.colors.action[6] === '#1F5BD8'`, `theme.colors.dark[7] === '#0E1217'`, `theme.fontFamily` starts with `"IBM Plex Sans"` and contains `"IBM Plex Sans Arabic"`, `theme.fontFamilyMonospace` starts with `"IBM Plex Mono"`, and that `tokens.css` (read with `fs`) contains `--cmx-canvas: #EEF1F4`, `--cmx-action: #1F5BD8`, `--cmx-stopped: #C42B1C`, and in the dark block `--cmx-canvas: #0E1217`, `--cmx-action: #5B8DEF`.
- [ ] **Step 2: Run** `cmx-web theme` → FAIL.
- [ ] **Step 3: Implement** tokens.css, theme.ts, font imports (`@fontsource/ibm-plex-sans/{400,500,600}.css`, `@fontsource/ibm-plex-sans-arabic/{400,500,600}.css`, `@fontsource/ibm-plex-mono/{400,500}.css`), body background `var(--cmx-canvas)`, text `var(--cmx-ink)`, DataTable header/rows (panel-alt header, 1 px row lines `--cmx-line-row`, hover panel-alt, selected `--cmx-selected` + 3 px inset bar via `box-shadow: inset 3px 0 0 var(--cmx-action)` mirrored for RTL with `[dir='rtl']`), keep existing print rules and RTL rules. Add packages with `docker run --rm -v "$PWD/web":/src -w /src node:22 npm install @fontsource/ibm-plex-sans @fontsource/ibm-plex-sans-arabic @fontsource/ibm-plex-mono`.
- [ ] **Step 4: Run** `cmx-web` (all) → all pass; commit; then `cmx-web-build` → build succeeds and `dist/assets` contains `.woff2` files (check the build output lists them).
- [ ] **Step 5: Commit** `feat(0.29.3): Control Room tokens, IBM Plex fonts and night-shift theme`.

### Task 2: Shell — graphite rail, collapsed rail, top bar, sign-in

**Files:**
- Modify: `web/src/components/AppLayout.tsx`, `web/src/styles.css` (rail classes), `web/src/pages/AuthPages.tsx` (layout/visual only), `web/src/locales/en.json`, `ar.json`
- Create: `web/src/components/rail.ts`, `web/src/components/rail.test.ts`

**Interfaces:**
- Consumes: Task 1 variables `--cmx-rail*`.
- Produces: `railCollapsed(): boolean`, `setRailCollapsed(v: boolean): void` (localStorage key `cmx.rail.collapsed`, safe when storage throws), `RAIL_WIDTH = { full: 248, collapsed: 64 }`.

- [ ] **Step 1: Write `rail.test.ts`** — default false; `setRailCollapsed(true)` then `railCollapsed()` true; storage that throws → returns false and setter doesn't throw.
- [ ] **Step 2: Run** `cmx-web rail` → FAIL.
- [ ] **Step 3: Implement** rail.ts; restyle AppLayout: navbar background `--cmx-rail`, section headings `--cmx-rail-heading` 11 px uppercase, items `--cmx-rail-text`, active item `--cmx-rail-active` with an inline-start 3 px action bar; collapse toggle (keys `nav.collapse` "Collapse menu" / `nav.expand` "Expand menu") at the rail foot (desktop only); collapsed = icons with `Tooltip` labels, width 64; header becomes panel white with a bottom 1 px line, product mark + tenant name, existing SiteSwitch/AlertBell/theme toggle/user menu unchanged in function. Sign-in page: canvas background, a 6 px-corner panel, Plex type, primary button action blue — same fields/flows.
- [ ] **Step 4: Run** `cmx-web` → all pass (incl. alignment, AuthPages tests).
- [ ] **Step 5: Commit** `feat(0.29.3): graphite menu rail with collapsed mode and new top bar`.

### Task 3: Status chips, codes and shared atoms

**Files:**
- Create: `web/src/components/StatusChip.tsx`, `web/src/components/tones.ts`, `web/src/components/tones.test.ts`, `web/src/components/CodeText.tsx`, `web/src/components/StatusChip.test.tsx`
- Modify: `web/src/components/WorkBadges.tsx`, `Badges.tsx`, `InventoryBadges.tsx`, `SlaBadge.tsx`, `AccessWindowsEditor.tsx` (`StoppedBadge` only), `web/src/components/PageHeader.tsx` (title 26/32 600, label-style crumbs), any chart/colour-map consumers of `woStatusColors`/`priorityColors`/`statusColors`/`criticalityColors` (keep exports; values become tone colours)

**Interfaces:**
- Produces: `type Tone = 'stopped'|'warning'|'caution'|'running'|'done'|'waiting'|'open'|'neutral'`; `woTone(s: WorkOrderStatus): Tone`, `priorityTone(p: WorkPriority): Tone`, `requestTone(s: WorkRequestStatus): Tone`, `assetTone(s: AssetStatus): Tone`, `criticalityTone(c: Criticality): Tone`, `toneColor(t: Tone): string` (CSS var `var(--cmx-<tone>)`), `toneIcon(t: Tone)` (Tabler: `IconAlertTriangleFilled` stopped, `IconAlertCircle` warning, `IconClock` caution, `IconPlayerPlayFilled` running, `IconCheck` done, `IconPlayerPause` waiting, `IconCircle` open, `IconMinus` neutral).
- Produces: `<StatusChip tone={Tone} label={string} customColor?: string size?: 'sm'|'md' />` (renders `[data-tone]` span with icon + label, chip bg/fg vars; `customColor` → Mantine light badge colour with the tone icon, per P3).
- Produces: `<CodeText>{code}</CodeText>` (span `.cmx-code`, `dir="ltr"`), props pass through (`fw`, `fz`, `component`/Anchor usage via `className="cmx-code"`).

- [ ] **Step 1: Write `tones.test.ts`** with the exact mapping table of ruling P4 (one assertion per value) and `Object.values(...)` check that no tone maps to the action colour (`toneColor(t)` never contains `action`).
- [ ] **Step 2: Write `StatusChip.test.tsx`** using `web/src/test/render.tsx`: chip HTML contains the label, `data-tone="running"`, and an `<svg`; `CodeText` HTML contains `dir="ltr"` and `cmx-code`.
- [ ] **Step 3: Run** `cmx-web tones StatusChip` → FAIL.
- [ ] **Step 4: Implement**; rewire `WoStatusBadge`, `PriorityBadge`, `WrStatusBadge`, `StatusBadge`, `CriticalityBadge`, SLA badges, stock badges and `StoppedBadge` to render `StatusChip` (same props and exports, so pages need no edits); colour-map exports return hex values of the tone strong colours for charts.
- [ ] **Step 5: Use `CodeText`** for work-order / request / asset / part / PO numbers in the list pages' number columns and detail-page headers (grep `w.number`, `assetNumber`, `partNumber`, `poNumber`, `requestNumber` in `pages/**`; swap the text node only).
- [ ] **Step 6: Run** `cmx-web` → all pass; commit `feat(0.29.3): status chips with icons and monospaced codes`.

### Task 4: Work-order list — toolbar, dense table, side panel

**Files:**
- Modify: `web/src/pages/work/WorkOrdersPage.tsx`, `web/src/components/list/ListTools.tsx` (row-height control), `web/src/components/list/FilterChips.tsx` (removable chip look), locales
- Create: `web/src/pages/work/WorkOrderSidePanel.tsx`, `web/src/pages/work/sidePanel.ts`, `web/src/pages/work/sidePanel.test.ts`

**Interfaces:**
- Consumes: `StatusChip`, `CodeText`, `woTone`, `priorityTone` (Task 3).
- Produces: `rowClickOpensPanel(width: number): boolean` (`width >= 1200`), `nextAction(w: { status: WorkOrderStatus; assignees: string[] }, can: (p: string) => boolean): 'assign'|'start'|'complete'|'open'` (unassigned & can edit → assign; Open/OnHold & can execute → start; InProgress & can execute → complete; else open), `rowDensity(): 'compact'|'comfortable'` / `setRowDensity(d)` (localStorage `cmx.list.density`).
- Produces: `<WorkOrderSidePanel id={string|null} onClose={() => void} />` (fetch `GET /work-orders/{id}` with react-query key `['work-order', id]` — the same key the detail page uses, check it; render code, title, status/priority chips, due/SLA, asset block (code mono, name, location path, asset state chip; downtime "down since" if the detail has it), assignees, cost centre, planned parts (code, name, qty) if present, buttons: next action → navigates to the full page (`/work-orders/{id}`) — no new mutations — and "Open full page").

- [ ] **Step 1: Write `sidePanel.test.ts`**: `rowClickOpensPanel(1199) === false`, `(1200) === true`; `nextAction` for: unassigned Open with edit → `'assign'`; assigned Open with execute → `'start'`; InProgress with execute → `'complete'`; any status without permissions → `'open'`; Completed → `'open'`; density default `'comfortable'`, set/get round trip, throwing storage safe.
- [ ] **Step 2: Run** `cmx-web sidePanel` → FAIL.
- [ ] **Step 3: Implement** helpers and panel. Restyle the page per `WorkOrders.dc.html`: tabs with counts first row (existing `WO_TABS` + counts), then a toolbar row: search, view segment, site, priority, type, trade, "More filters", Views/Columns/Export (`ListTools`) at inline-end, row-height toggle (keys `list.rowHeight`, `list.compact`, `list.comfortable`); filter chips as removable outline chips; table: number column as `CodeText` link, title + asset code/name second line, status/priority chips, due in label colour (late in stopped colour via existing `SlaText`), `verticalSpacing` from density (`compact` → 4, `comfortable` → `xs`), selected row class `cmx-row-selected`. Layout: table and panel side by side (panel 400 px, inline-end, sticky, panel background, 1 px inline-start line) when a row is selected on wide screens; Esc / close button clears it. All existing filters, bulk bar, modals, export and saved views unchanged.
- [ ] **Step 4: Run** `cmx-web` → all pass.
- [ ] **Step 5: Commit** `feat(0.29.3): work-order list toolbar, dense table and side panel`.

### Task 5: Manager overview (Dashboard)

**Files:**
- Modify: `web/src/pages/home/DashboardSections.tsx`, `HomePage.tsx`, `HomeCards.tsx`, `Counters.tsx` (visual only), locales
- Create: `web/src/pages/home/attention.ts`, `web/src/pages/home/attention.test.ts`

**Interfaces:**
- Consumes: `StatusChip`, `CodeText`, tones (Task 3); `Dashboard` type and `useDashboard()` already in DashboardSections.
- Produces: `attentionItems(urgent: Dashboard['work']['urgent'], today: string): { id: string; number: string; title: string; assetNumber?: string | null; late: boolean; daysLate: number; priority: WorkPriority; status: WorkOrderStatus }[]` — sorted late first (most days late first), then by priority (Urgent > High > Medium > Low), then due date; `daysLate` = whole days past `dueDate` (0 when not late or no due date).

- [ ] **Step 1: Write `attention.test.ts`**: three items (not late Urgent; 3 days late Medium; 1 day late High) → order 3-days, 1-day, not-late; `daysLate` 3/1/0; null due date → not late, sorted after late items.
- [ ] **Step 2: Run** `cmx-web attention` → FAIL.
- [ ] **Step 3: Implement** per `Dashboard.dc.html` and ruling P6: page title "Operations overview"-style header with date line (use existing greeting/title keys where present; new keys `home.overviewTitle`, `home.needsAttention`, `home.mostUrgentFirst`, `home.daysLate` (plural, Arabic six forms), `home.workBySite`); four KPI tiles (large 600 numbers, label caption, small sub-line in label colour or stopped colour when late > 0, each still a link to the same filtered list as today); "Needs attention" panel (rows: `CodeText` number · title · asset code, late chip "N d late" stopped tone, Open button → full page); "Work by site" table (site, open, late in stopped colour when > 0, done 30 d) when `bySiteWork.length > 1`; asset sections and role-home cards keep their data, restyled with panels/labels. Remove nothing a role home can configure.
- [ ] **Step 4: Run** `cmx-web` → all pass (incl. existing home tests).
- [ ] **Step 5: Commit** `feat(0.29.3): manager overview with needs-attention list`.

### Task 6: Technician phone job screen (day, night, Arabic)

**Files:**
- Modify: `web/src/tech/TechApp.tsx` (header: night toggle, sync strip), `web/src/tech/JobPage.tsx`, `web/src/tech/Checklist.tsx`, `web/src/tech/JobExtras.tsx`, `web/src/components/AnswerButtons.tsx`, `web/src/styles.css` (`.tech-*` classes), locales
- Create: `web/src/tech/jobLayout.ts`, `web/src/tech/jobLayout.test.ts`

**Interfaces:**
- Consumes: `StatusChip`, `CodeText`, tones, `.cmx-hazard` (Tasks 1, 3).
- Produces: `primaryJobAction(status: WorkOrderStatus): 'start'|'pause'|'finish'|null` (Open/OnHold → start; InProgress → finish; others → null) and `secondaryJobAction(status): 'hold'|'pause'|null` (Open → hold; InProgress → pause, mapping to the existing hold flow; others null). `TECH_BAR_HEIGHT = 72`.

- [ ] **Step 1: Write `jobLayout.test.ts`** for every `WorkOrderStatus` value of both functions.
- [ ] **Step 2: Run** `cmx-web jobLayout` → FAIL.
- [ ] **Step 3: Implement** per `TechJob*.dc.html`: header row (back, `CodeText` number, type · trade label), sync strip under the header when offline or changes are waiting (existing `online`/queue data: "No signal · N changes saved on this phone" — reuse existing keys if present, else `tech.syncStrip` plural with six Arabic forms), due chip (caution/stopped tone from existing `dueLabel`) + priority chip, title 22/28, asset block (asset code mono, name, location, asset state chip; scan-to-confirm button only where the page already has asset scan — `AssetCheck`/scan flow; do not add a new check), safety card with `.cmx-hazard` band on top for safety steps, steps as large numbered rows (number circle 32 px, 15 px text, done state with check), reading inputs 48 px high with unit and "Normal a–b" line when the step has limits, answer buttons 48 px ("works"/"fault" etc. — existing labels), photo button, fixed bottom action bar (`TECH_BAR_HEIGHT`, panel background, top 1 px line, safe-area padding) with the secondary action (outline) and primary action (filled action blue, ≥ 48 px) wired to the EXISTING start / hold / complete handlers; page bottom padding `TECH_BAR_HEIGHT + 16`. Night toggle in the tech header (`tech.nightMode` / `tech.dayMode` labels) using `useMantineColorScheme`. My jobs list cards: code mono, chips, due line. Everything works offline as before.
- [ ] **Step 4: Run** `cmx-web` → all pass (Checklist, StockPages tests etc.).
- [ ] **Step 5: Commit** `feat(0.29.3): technician job screen with bottom action bar and night mode`.

### Task 7: Charts, reports, detail pages, hardcoded colours, Arabic sweep

**Files:**
- Create: `web/src/components/chartColors.ts`, `web/src/components/chartColors.test.ts`
- Modify: `web/src/pages/reports/ReportsPage.tsx`, `BudgetsPage.tsx`, `pages/assets/AssetMeasurements.tsx`, `AssetCosts.tsx`, `pages/settings/AiUsageSettings.tsx`, `pages/home/DashboardSections.tsx` (charts only), `pages/work/WorkOrderDetailPage.tsx` (header + section panels visual only), files with hardcoded hex colours or `color="blue"`-style status colours found by `grep -rnE "#[0-9a-fA-F]{6}|color=\"(blue|cyan|teal|indigo)\"" web/src --include=*.tsx`, locales (any missing Arabic)

**Interfaces:**
- Produces: `chartSeries(n: number): string[]` (neutral greys first: `var(--cmx-ink-2)`, then `var(--cmx-label)`, `var(--cmx-control-border)`, …, never tone colours unless asked), `CHART_HIGHLIGHT = 'var(--cmx-action)'`, `chartTone(t: Tone): string`.

- [ ] **Step 1: Write `chartColors.test.ts`**: `chartSeries(3)` length 3, all distinct, none equal to `CHART_HIGHLIGHT`; `chartSeries(12)` length 12 (cycles allowed after the palette length).
- [ ] **Step 2: Run** `cmx-web chartColors` → FAIL.
- [ ] **Step 3: Implement**; charts use `chartSeries`/`chartTone` (status breakdowns use tone colours; quantities use neutral bars with the current period in `CHART_HIGHLIGHT`); grid lines `--cmx-line`; tooltips panel background. Replace status-meaning hardcoded colours with tones and decorative blue with the action colour. WorkOrderDetailPage: header with `CodeText` number + chips, sections as 6 px panels with `.cmx-label` headings — no section moved or removed. Check `ar.json` has every key `en.json` has (write a tiny one-off script; do not commit it); add missing Arabic.
- [ ] **Step 4: Run** `cmx-web` → all pass; commit; `cmx-web-build` → succeeds.
- [ ] **Step 5: Commit** `feat(0.29.3): chart palette, report and detail pages in the new look`.

(CHANGELOG, the decisions file and screenshots are done by the controller after the final review.)
