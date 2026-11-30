# CMX 0.29.6 Picker Fixes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close 0.29.5's three open items:
- the site box in forms can't be emptied;
- the asset's site shows when the asset box isn't narrowed to a site;
- filters never judge an asset whose place isn't known yet.

**Architecture:** Three small pure helpers carry the rules, each tested on its own. `usePlaceFields` and `AssetPicker` call them. No server change.

**Tech Stack:** React 19 + Mantine 8, TypeScript, Vitest (no DOM).

**Spec:** `docs/superpowers/specs/2026-11-30-picker-fixes-0.29.6-design.md` (approved on 30 Nov 2026).

## Global Constraints

- No server change and no database change.
- Exact second-line formats:
  - not narrowed to a site, with a location: `"<siteName> › <locationPath>"`;
  - not narrowed, no location: `"<siteName>"`;
  - a search hit with a parent: `"<in-parent text> · <place>"`;
  - narrowed to a site: unchanged from 0.29.5 (`locationPath`, or `"<in-parent text> · <locationPath>"` for a search hit with a parent).
  - The in-parent text is the existing `place.inParent` key.
- "Not narrowed to a site" means the `AssetPicker` `siteId` prop is null or undefined.
- Form mode: the site Select has `clearable={false}` and `allowDeselect={false}`. Filter mode: `clearable` and `allowDeselect` both true.
- Filter mode: `rememberedAsset` returns `null` (no capture) while neither the picked option nor `initialAsset` knows the asset's place. Form mode is unchanged (R5: capture once).
- Commits go on `fix/pickers-0.29.6`, each with the trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.
- Tests:
  - `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/fixes-0.29.6 /Users/mohamedfahmy/Projects/cmx-helpers/cmx-web <pattern>`;
  - the build, on the committed head: `BRANCH=fix/pickers-0.29.6 /Users/mohamedfahmy/Projects/cmx-helpers/cmx-web-build`.

## Review Focus

1. An option that has no `siteName` (an old cached page) must not show "undefined ›". Test in Task 1 (`no site name falls back to the path`).
2. Filter mode with an asset whose place arrives later: before it arrives, a location edit keeps the asset with no note. After it arrives, the asset is judged normally. Test in Task 1 (`rememberedAsset`).
3. Form mode with a place-less `initialAsset` keeps 0.29.5's captured behaviour. The existing `assetOptions` tests must still pass.

---

### Task 1: The three rules as tested helpers, wired in

**Files:**
- Modify:
  - `web/src/components/place/assetOptions.ts`;
  - `web/src/components/place/assetOptions.test.ts`;
  - `web/src/components/place/usePlaceFields.tsx` (site Select; `rememberedAsset` call);
  - `web/src/components/AssetPicker.tsx` (options' `sub` line);
  - `CHANGELOG.md`;
  - `docs/SITES_AND_ACCESS.md`.

**Interfaces — Produces:**
- `export function siteBoxBehaviour(mode: PlaceMode): { clearable: boolean; allowDeselect: boolean }` in `assetOptions.ts` (or a new `place/siteBox.ts` with its own test).
- `export function assetSubLine(o: AssetOption, opts: { searching: boolean; withSite: boolean }, inParent: (n: string) => string): string | null` in `assetOptions.ts`.
- `rememberedAsset(value, picked, initial, captured, mode: PlaceMode = 'form')` gains a last parameter `mode`. In `'filter'`, when no source knows its place, it returns `null` and captures nothing.

- [ ] **Step 1: Write the failing tests** (`assetOptions.test.ts`):
  - `siteBoxBehaviour`: `'form'` → `{ clearable: false, allowDeselect: false }`; `'filter'` → `{ clearable: true, allowDeselect: true }`.
  - `assetSubLine`, with `inParent = (n) => \`in ${n}\``:
    - narrowed: `{ locationPath: 'Main Building › Warehouse', siteName: 'Cairo' }` with `withSite:false` → `'Main Building › Warehouse'`;
    - not narrowed → `'Cairo › Main Building › Warehouse'`;
    - not narrowed, no location → `'Cairo'`;
    - search hit with a parent, not narrowed → `'in AST-00027 · Cairo › Main Building › Warehouse'`;
    - search hit with a parent, narrowed → `'in AST-00027 · Main Building › Warehouse'`;
    - parent given but not searching → no "in …";
    - `no site name falls back to the path` (Review Focus 1): no `siteName`, `withSite:true` → `'Main Building › Warehouse'`;
    - nothing known → `null`.
  - `rememberedAsset`:
    - `in a filter an asset with no known place is not judged`: `mode 'filter'`, value `{ S1, null, 'A1' }`, initial `{ id:'A1', assetNumber, name }` → `null`, and `captured` stays empty;
    - `in a filter the asset is judged once its place is known`: same, then an initial with `siteId:'S1', locationId:'R1'` → `{ id:'A1', siteId:'S1', locationId:'R1' }`;
    - the existing form-mode tests are unchanged and pass.
  - Pin the 0.29.5 deferred minor in `placeChange.test.ts`: `a site edit keeps an asset it cannot judge`. Value `{ S1, B1, 'A1' }`, site edit to S2 with `asset: null` → `assetId: 'A1'`, `cleared: ['location']` (the location belongs to S1).
- [ ] **Step 2:** `cmx-web assetOptions` and `cmx-web placeChange`. Expect FAIL.
- [ ] **Step 3: Implement the helpers and wire them in.**
  - `usePlaceFields` site Select spreads `siteBoxBehaviour(mode)`, replacing today's `clearable={mode === 'filter'}`.
  - `usePlaceFields` passes `mode` to `rememberedAsset`.
  - `AssetPicker` builds each option's `sub` with `assetSubLine(o, { searching, withSite: !siteId }, (n) => t('place.inParent', { number: n }))`.
- [ ] **Step 4:** Run `cmx-web assetOptions`, `cmx-web placeChange`, `cmx-web PlacePicker`, the whole web suite, then commit and `cmx-web-build`. Expect all to pass.
- [ ] **Step 5: Docs.**
  - `CHANGELOG.md`: a new top section `## [0.29.6] - 2026-11-30` in the project's style. It covers the three fixes for office users and says the client data import moves to 0.29.7. In the 0.29.5 entry, leave its "moves to 0.29.6" line as history.
  - `docs/SITES_AND_ACCESS.md` "Picking a site, location and asset" section gains three sentences:
    - in forms the site can be changed but not emptied;
    - without a chosen site, each asset shows its site;
    - a filter opened from a link doesn't judge the asset until CMX knows where it is.
- [ ] **Step 6:** Commit `fix(0.29.6): site can't be emptied in forms, assets show their site, filters wait for the asset's place`.

Release (`scripts/release.sh 0.29.6` with `RELEASE_DRIVE_DIR`), merging and pushing wait for the owner.
