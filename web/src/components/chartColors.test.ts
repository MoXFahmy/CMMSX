import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { assetStatusChartColor, CHART_HIGHLIGHT, chartSeries, chartTone, groupSlices, isCurrentPeriod, kpiValueSize, sliceColor } from './chartColors';
import { toneColor } from './tones';

describe('chartColors', () => {
  it('gives distinct neutral series that never use the highlight', () => {
    const s = chartSeries(3);
    expect(s).toHaveLength(3);
    expect(new Set(s).size).toBe(3);
    expect(s).not.toContain(CHART_HIGHLIGHT);
    expect(s[0]).toBe('var(--cmx-chart-1)');
    expect(chartSeries(1)).toEqual(['var(--cmx-ink-2)']);
  });
  it('cycles after the palette length', () => {
    expect(chartSeries(12)).toHaveLength(12);
    expect(chartSeries(0)).toEqual([]);
  });
  it('highlights the current period with the action colour', () => {
    expect(CHART_HIGHLIGHT).toBe('var(--cmx-action)');
  });
  it('maps a tone to its strong colour', () => {
    expect(chartTone('stopped')).toBe(toneColor('stopped'));
  });
  it('gives the three neutral asset statuses three different greys, and the others their tones', () => {
    const grey = (['Inactive', 'InStorage', 'Disposed'] as const).map(assetStatusChartColor);
    expect(new Set(grey).size).toBe(3);
    expect(assetStatusChartColor('Active')).toBe('var(--cmx-running)');
    expect(assetStatusChartColor('UnderRepair')).toBe('var(--cmx-warning)');
  });
  it('recognises the current period labels', () => {
    const now = new Date(2026, 10, 29);
    expect(isCurrentPeriod('Nov 2026', now)).toBe(true);
    expect(isCurrentPeriod('2026-11', now)).toBe(true);
    expect(isCurrentPeriod('2026', now)).toBe(true);
    expect(isCurrentPeriod('Oct 2026', now)).toBe(false);
    expect(isCurrentPeriod(undefined, now)).toBe(false);
  });
  it('has chart tokens in light and dark: six values, no duplicates, adjacent entries differ', () => {
    const css = readFileSync(fileURLToPath(new URL('../tokens.css', import.meta.url)), 'utf8');
    const at = css.indexOf("[data-mantine-color-scheme='dark']");
    for (const block of [css.slice(0, at), css.slice(at)]) {
      const v = [1, 2, 3, 4, 5, 6].map((n) => new RegExp(`--cmx-chart-${n}:\\s*(#[0-9A-Fa-f]{6})`).exec(block)?.[1]?.toUpperCase());
      expect(v.every(Boolean)).toBe(true);
      expect(new Set(v).size).toBe(6);
      v.slice(1).forEach((c, i) => expect(c).not.toBe(v[i]));
    }
  });

  it('keeps up to six donut slices as they are', () => {
    const rows = [1, 2, 3, 4, 5, 6].map((n) => ({ name: `r${n}`, value: n }));
    expect(groupSlices(rows, 'Other')).toEqual(rows);
  });
  it('groups the smallest rows into one Other slice so no colour repeats', () => {
    const rows = [5, 1, 9, 2, 8, 3, 7, 4].map((v) => ({ name: `r${v}`, value: v }));
    const out = groupSlices(rows, 'Other');
    expect(out).toHaveLength(6);
    expect(out.map((r) => r.name)).toEqual(['r5', 'r9', 'r8', 'r7', 'r4', 'Other']);
    expect(out[5]).toEqual({ name: 'Other', value: 1 + 2 + 3, other: true });
    expect(new Set(out.map((_, i) => sliceColor(i))).size).toBe(6);
  });
  it('shrinks long KPI values instead of letting them wrap', () => {
    expect(kpiValueSize('1,234', 30)).toBe(30);
    expect(kpiValueSize('12,345', 30)).toBe(26);
    expect(kpiValueSize('$6,579,704', 30)).toBe(22);
    expect(kpiValueSize('$6,579,704', 32)).toBe(22);
  });
});
