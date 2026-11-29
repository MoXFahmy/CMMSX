import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { assetStatusChartColor, CHART_HIGHLIGHT, chartSeries, chartTone, isCurrentPeriod } from './chartColors';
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
});
