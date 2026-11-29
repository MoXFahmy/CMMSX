import { describe, expect, it } from 'vitest';
import { assetStatusChartColor, CHART_HIGHLIGHT, chartSeries, chartTone, isCurrentPeriod } from './chartColors';
import { toneColor } from './tones';

describe('chartColors', () => {
  it('gives distinct neutral series that never use the highlight', () => {
    const s = chartSeries(3);
    expect(s).toHaveLength(3);
    expect(new Set(s).size).toBe(3);
    expect(s).not.toContain(CHART_HIGHLIGHT);
    expect(s[0]).toBe('var(--cmx-ink-2)');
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
});
