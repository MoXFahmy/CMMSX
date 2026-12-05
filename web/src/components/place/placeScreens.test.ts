import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

/**
 * 0.29.5: every screen that picks a place goes through the shared rules (PlacePicker / usePlaceFields),
 * so site, location and asset stay linked everywhere.
 */
const src = (rel: string) => readFileSync(fileURLToPath(new URL(`../../${rel}`, import.meta.url)), 'utf8');

const all = Object.entries(
  import.meta.glob(['/src/**/*.tsx', '!/src/**/*.test.tsx'], { query: '?raw', import: 'default', eager: true }),
) as [string, string][];

describe('place screens', () => {
  it('each form uses the shared place fields in form mode', () => {
    for (const f of ['pages/work/WorkOrderFormPage.tsx', 'pages/work/WorkRequestsPage.tsx', 'pages/pm/PmScheduleFormPage.tsx', 'pages/assets/AssetFormPage.tsx']) {
      const text = src(f);
      expect(text, f).toContain('PlacePicker');
      expect(text, f).toContain('mode="form"');
    }
    expect(src('pages/assets/AssetFormPage.tsx')).toContain('assetScope="site"');
  });

  it('each list filter uses the shared place fields in filter mode', () => {
    for (const f of ['pages/work/WorkOrdersPage.tsx', 'pages/work/WorkRequestsPage.tsx', 'pages/pm/PmPage.tsx', 'pages/assets/AssetsPage.tsx', 'pages/planning/PlanningPage.tsx', 'pages/reports/ReportsPage.tsx']) {
      const text = src(f);
      expect(text, f).toContain('usePlaceFields(');
      expect(text, f).toContain("mode: 'filter'");
    }
  });

  it('no screen picks a place without the shared rules', () => {
    const importRe = /import\s*(type\s*)?\{[^}]*\b(AssetPicker|LocationPicker)\b[^}]*\}/g;
    // AssetHealth.tsx (0.37.0): the Health tab's add-link picker chooses another asset to link to, not the record's own place, as in AssetParts and AssetListEditor.
    // IsolationPointsTab.tsx (0.40.0): the isolation point's own asset is the record's field, not a place on a work screen.
    const assetAllowed = ['AssetParts.tsx', 'PmPage.tsx', 'PartUnits.tsx', 'AssetListEditor.tsx', 'AssetHealth.tsx', 'IsolationPointsTab.tsx'];
    expect(all.length).toBeGreaterThan(100); // the glob found the sources, so the scan below is not vacuous
    const bad: string[] = [];
    for (const [path, text] of all) {
      if (path.startsWith('/src/components/place/')) continue;
      for (const m of text.matchAll(importRe)) {
        const name = /\bLocationPicker\b/.test(m[0]) ? 'LocationPicker' : 'AssetPicker';
        if (name === 'AssetPicker' && assetAllowed.some((a) => path.endsWith('/' + a))) continue;
        bad.push(`${path.replace(/^\//, '')} imports ${name}: use PlacePicker or usePlaceFields (0.29.5)`);
      }
    }
    expect(bad).toEqual([]);
  });
});
