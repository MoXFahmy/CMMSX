# CMX 0.29.3 — "Control Room" UI redesign (design)

Approved by the owner on 28 Nov 2026. Source brief: Drive `1000 CMX/CMX UI proposal (Control Room)/README.md` and the six mock-ups
beside it (`Main`, `Dashboard`, `WorkOrders`, `TechJob`, `TechJobNight`, `TechJobArabic` `.dc.html`). The owner took every direction
and scope decision; this document records them and the build rulings. Built unattended: rulings are listed at the end and in Drive
"CMX 0.29.3 decisions made during the build.md".

## Intent

Make CMX look and behave like a calm plant control room (ISA-101 high-performance HMI): grey, quiet screens where colour means
something, so an overdue or stopped mark is seen at once. Codes are first-class and monospaced. Built for the field: big touch targets,
one main action at the thumb, a real night-shift dark mode, English and Arabic as equals.

## Goals

1. New look everywhere through the Mantine theme, CSS variables and shared components: Control Room tokens (light + dark), IBM Plex
   Sans / Sans Arabic / Mono self-hosted with `@fontsource`, 4 px control corners / 6 px panels, thin 1 px lines, no heavy shadows.
2. Graphite left rail (`#161B22`) with section headings; a collapsible icon-only rail for power users (remembered per device).
3. One status-chip system: every work-order, request, asset and priority chip carries an icon and colour from the status palette
   (stopped/overdue red, warning orange, due yellow, running teal, done green, waiting neutral, open outline). The action blue is never a status.
4. Codes (WO, asset, part, PO numbers, readings) shown in IBM Plex Mono with tabular figures.
5. Manager overview (Dashboard): four KPI tiles, "Needs attention" (most urgent first, each with its next action), work by site,
   planned vs completed (neutral bars, current week in action blue) — built only from data CMX already returns.
6. Work-order list: tabs with counts, active filters as removable chips, quick filters, More filters, Views, Columns, row height,
   Export; dense table with mono codes and chips; a selected row opens a side panel (asset state, downtime, parts, next action) with
   "Open full page". Row click still reaches the full page (link / "Open full page").
7. Technician job screen (phone, `/tech`): offline/sync strip, due chip, asset tag block with scan-to-confirm (where the feature exists),
   hazard-band safety card, large numbered steps with reading entry and normal range, answer buttons, add photo, and a fixed bottom action
   bar with the main action at the thumb — in day, night and Arabic.
8. Dark "night shift" palette and full Arabic/RTL parity for all of the above; charts follow the palette.

## Non-goals

- No new features, routes, permissions, API endpoints or data. No server changes except what new texts need (none expected).
- No change to print layouts' structure (print stays black on white; fonts may change).
- No redesign of every form page beyond what the theme and shared components give them.

## Anti-goals

- No page-by-page colour hacks: restyle through the theme, CSS variables and shared components.
- No colour-only meaning: every status chip has an icon and a word.
- No blue status chips (blue is the action colour).
- No external font or asset requests (the content policy allows `'self'` only).
- No fake data: anything a mock-up shows that CMX lacks (e.g. "Last failure 38 days ago", reading-out-of-limits rows if no endpoint)
  is left out and listed as a follow-up.

## Constraints

- React 19, Mantine 8, mantine-datatable, @mantine/charts/recharts, react-query, Vitest; Capacitor shell loads `/tech`.
- Guard tests stay green: `web/src/alignment.test.ts` (no `ta="right"`, physical `ml/mr/pl/pr`, `borderLeft/Right`; use `ta="end"`,
  `ms/me/ps/pe`, `borderInlineStart`) and server `ArabicCoverageTests`. New texts in `en.json` and `ar.json` (Arabic plurals: six forms).
- Fonts: `@fontsource/ibm-plex-sans`, `@fontsource/ibm-plex-sans-arabic`, `@fontsource/ibm-plex-mono` (latin + arabic subsets only,
  weights 400/500/600) bundled by Vite.
- Contrast ≥ 4.5:1 for text; touch targets ≥ 48 px on the phone screens.

## Tokens

Light: canvas `#EEF1F4`, panel `#FFFFFF`, panel-alt `#F5F7F9`, line `#D5DBE1` (rows `#E3E8ED`), control border `#B8C2CC`/`#C5CDD6`,
ink `#14191F`, ink-2 `#4A5562`/`#3E4955`, label `#5F6B78`; rail `#161B22`, active `#2A3340`, rail text `#C5CDD6`, rail headings `#8C98A5`;
action `#1F5BD8` (hover `#1949B0`), selected row `#E7EEFC` + 3 px inset bar.
Status (dot / chip bg / chip text / icon): stopped-overdue `#C42B1C`/`#FCE9E7`/`#A8241A`/triangle; warning-high `#D9650F`/`#FDEEDF`/`#B4510A`;
caution-due `#F2C200`/`#FFF3C4`/`#6B5300`/clock; running `#0B7A8F`/`#DFF1F4`/`#0A6576`/play; done `#1E7B3A`/`#E2F2E7`/`#1A6A32`/check;
waiting `#ECEFF2`/`#3E4955`/pause; open outline `#C5CDD6`/ring. Safety hazard band
`repeating-linear-gradient(135deg, #F2C200 0 10px, #14191F 10px 20px)`.
Dark: canvas `#0E1217`, panel `#161C23`, line `#29323D` (rows `#232B35`), ink `#E6EBF0`, secondary `#9AA6B2`/`#C6CFD8`, action `#5B8DEF`
with text `#08101F`, selected `#18233A`, running `#0E3A42`/`#8FDDEA`, done `#10301B`/`#86D9A0`, fault `#3A1512`/`#FF9C91`.
Type: page title 26–28/32–34 600; section 16–20 600; body 14/20; labels 11–12 600 uppercase +0.08em; phone title 22/28, body 15.

## Decisions (owner, 28 Nov)

Full redesign; light, dark and Arabic; its own version 0.29.3 before 0.30.0. 29 Nov: merge and release locally without stopping
(the main session pushes).

## Build rulings

Recorded during the build in the plan (`docs/superpowers/plans/2026-11-29-control-room-ui-0.29.3.md`, "Planning rulings") and in the
Drive decisions file.
