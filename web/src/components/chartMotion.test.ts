import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { chartAnimation } from './chartMotion';

/**
 * 0.43.0 (D38): charts never move in a help picture. The nine chart files of D38 draw Mantine charts, and @mantine/charts already gives
 * every series `isAnimationActive: false` before it spreads the chart's own `lineProps`, `barProps`, `areaProps` or `pieProps`. Passing
 * `chartAnimation()` there would switch animation on for every real user (it is true without `navigator.webdriver`). So the rule pinned
 * here is: no chart turns animation on except through `chartAnimation()`, and the installed Mantine still turns it off.
 */
const D38 = [
  '/src/components/KpiTrendChart.tsx',
  '/src/pages/assets/AssetCosts.tsx',
  '/src/pages/assets/AssetHealth.tsx',
  '/src/pages/assets/AssetHealthPage.tsx',
  '/src/pages/assets/AssetMeasurements.tsx',
  '/src/pages/home/DashboardSections.tsx',
  '/src/pages/inventory/StockRecommendations.tsx',
  '/src/pages/reports/ReportChart.tsx',
  '/src/pages/settings/AiUsageSettings.tsx',
];

const sources = Object.entries(
  import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx', '!/src/**/*.test.ts', '!/src/**/*.test.tsx'], { query: '?raw', import: 'default', eager: true }),
) as [string, string][];

/** A file of the installed @mantine/charts (web/node_modules). */
const mantine = (rel: string) => readFileSync(fileURLToPath(new URL(`../../node_modules/@mantine/charts/esm/${rel}`, import.meta.url)), 'utf8');

/** The index of the `{` that opens the object literal holding position `at` (braces counted backwards). */
const objectStart = (text: string, at: number) => {
  let depth = 0;
  for (let i = at - 1; i >= 0; i--) {
    if (text[i] === '}') depth++;
    else if (text[i] === '{') {
      if (depth === 0) return i;
      depth--;
    }
  }
  return -1;
};

describe('chart motion', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('is on for people and off in an automated browser (navigator.webdriver)', () => {
    expect(chartAnimation()).toBe(true);
    vi.stubGlobal('navigator', { webdriver: true });
    expect(chartAnimation()).toBe(false);
    vi.stubGlobal('navigator', { webdriver: false });
    expect(chartAnimation()).toBe(true);
  });

  it('finds the nine chart files of D38, each drawing a Mantine chart', () => {
    const byPath = new Map(sources);
    for (const path of D38) {
      expect(byPath.has(path), path).toBe(true);
      expect(byPath.get(path), path).toMatch(/from '@mantine\/charts'/);
    }
  });

  it('turns animation on nowhere except through chartAnimation()', () => {
    expect(sources.length).toBeGreaterThan(100); // the glob found the sources, so the scan is not vacuous
    const settings = sources.flatMap(([path, text]) =>
      [...text.matchAll(/isAnimationActive\s*(?:=\s*\{|:)\s*([^,}\n]+)/g)].map((m) => ({ path, value: m[1].trim() })));
    expect(settings.filter((s) => s.value !== 'chartAnimation()' && s.value !== 'false')).toEqual([]);
  });

  it('relies on @mantine/charts switching series animation off before the chart props are spread', () => {
    // [file, the series element, the spread of the chart's own props into it]; CompositeChart (AssetHealthPage) spreads all three kinds.
    const cases: [string, string, string][] = [
      ['LineChart/LineChart.mjs', 'Line', '...typeof lineProps === "function" ? lineProps(item) : lineProps'],
      ['BarChart/BarChart.mjs', 'Bar', '...typeof barProps === "function" ? barProps(item) : barProps'],
      ['CompositeChart/CompositeChart.mjs', 'Line', '...typeof lineProps === "function" ? lineProps(item) : lineProps'],
      ['CompositeChart/CompositeChart.mjs', 'Area', '...typeof areaProps === "function" ? areaProps(item) : areaProps'],
      ['CompositeChart/CompositeChart.mjs', 'Bar', '...typeof barProps === "function" ? barProps(item) : barProps'],
      ['DonutChart/DonutChart.mjs', 'Pie', '...pieProps'],
    ];
    for (const [file, series, spread] of cases) {
      const text = mantine(file);
      const at = text.indexOf(spread);
      expect(at, `${file}: ${spread}`).toBeGreaterThan(0);
      // The props object the spread sits in belongs to the series element (`jsx(Line, {` …), and it sets isAnimationActive: false
      // before the spread, so only a chart's own props could turn animation on, and the scan above allows none.
      const open = objectStart(text, at);
      expect(open, `${file}: ${spread}`).toBeGreaterThan(0);
      expect(text.slice(Math.max(0, open - 80), open), file).toMatch(new RegExp(`(createElement|jsx)\\(\\s*${series},\\s*$`));
      expect(text.slice(open, at), file).toContain('isAnimationActive: false');
    }
  });
});
