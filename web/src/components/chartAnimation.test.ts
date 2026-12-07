import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

/**
 * 0.43.0 (D38, controller ruling): charts never move in a help picture. The nine chart files of D38 draw Mantine charts, and
 * @mantine/charts already gives every series `isAnimationActive: false` before it spreads the chart's own `lineProps`, `barProps`,
 * `areaProps` or `pieProps` (8.3.18: LineChart.mjs, BarChart.mjs, CompositeChart.mjs, DonutChart.mjs). So no code switches animation off
 * for the capture; the rule pinned here is that no source switches it on, and that the installed Mantine still switches it off.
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

/**
 * Every `isAnimationActive` in a source that is not set to `false`: the JSX shorthand (`<Line isAnimationActive />`, which means true),
 * `={true}` or any other expression, a string attribute, or an object key with another value. Each comes back as the text after the
 * name, so a failure shows what was written.
 */
const animationSwitches = (text: string) =>
  [...text.matchAll(/\bisAnimationActive\b([^\n]{0,40})/g)]
    .map((m) => m[1])
    .filter((after) => !/^\s*(?:=\s*\{\s*false\s*\}|:\s*false\b)/.test(after));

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

describe('chart animation', () => {
  it('finds the nine chart files of D38, each drawing a Mantine chart', () => {
    const byPath = new Map(sources);
    for (const path of D38) {
      expect(byPath.has(path), path).toBe(true);
      expect(byPath.get(path), path).toMatch(/from '@mantine\/charts'/);
    }
  });

  it('recognises every way of switching animation on, and allows only false', () => {
    expect(animationSwitches('<Line isAnimationActive />')).toHaveLength(1);
    expect(animationSwitches('<Line\n  isAnimationActive\n  dataKey="x"\n/>')).toHaveLength(1);
    expect(animationSwitches('<Bar isAnimationActive={true} />')).toHaveLength(1);
    expect(animationSwitches('<Bar isAnimationActive={ready} />')).toHaveLength(1);
    expect(animationSwitches('<Bar isAnimationActive="true" />')).toHaveLength(1);
    expect(animationSwitches('lineProps={{ isAnimationActive: true }}')).toHaveLength(1);
    expect(animationSwitches('barProps={{ isAnimationActive: !reduced }}')).toHaveLength(1);
    expect(animationSwitches('<Line isAnimationActive={false} /> lineProps={{ isAnimationActive: false }} <Bar isAnimationActive={ false } />')).toEqual([]);
  });

  it('switches animation on nowhere in the app', () => {
    expect(sources.length).toBeGreaterThan(100); // the glob found the sources, so the scan is not vacuous
    const on = sources.flatMap(([path, text]) => animationSwitches(text).map((after) => `${path}: isAnimationActive${after}`));
    expect(on).toEqual([]);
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
      // before the spread, so only a chart's own props could switch animation on, and the scan above allows none.
      const open = objectStart(text, at);
      expect(open, `${file}: ${spread}`).toBeGreaterThan(0);
      expect(text.slice(Math.max(0, open - 80), open), file).toMatch(new RegExp(`(createElement|jsx)\\(\\s*${series},\\s*$`));
      expect(text.slice(open, at), file).toContain('isAnimationActive: false');
    }
  });
});
