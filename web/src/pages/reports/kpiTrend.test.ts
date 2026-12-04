import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { axesFor, MAX_KPIS, MONTH_CHOICES, toChartData, trendQuery, type KpiSeries, type KpiUnit } from './kpiTrend';

const s = (key: string, unit: KpiUnit, values: (number | null)[] = []): KpiSeries => ({ key, name: key, unit, values });

describe('axesFor', () => {
  it('uses one axis for one unit', () => {
    expect(axesFor([s('wo-raised', 'count'), s('wo-completed', 'count'), s('backlog-end', 'count')])).toEqual({ left: ['wo-raised', 'wo-completed', 'backlog-end'], right: [] });
    expect(axesFor([s('wo-on-time', 'percent'), s('pm-compliance', 'percent')])).toEqual({ left: ['wo-on-time', 'pm-compliance'], right: [] });
    expect(axesFor([])).toEqual({ left: [], right: [] });
  });

  it('puts percent on a second axis next to counts', () => {
    expect(axesFor([s('wo-raised', 'count'), s('wo-on-time', 'percent')])).toEqual({ left: ['wo-raised'], right: ['wo-on-time'] });
    // Percent first: the counts still take the main axis.
    expect(axesFor([s('pm-compliance', 'percent'), s('breakdowns', 'count'), s('wo-raised', 'count')])).toEqual({ left: ['breakdowns', 'wo-raised'], right: ['pm-compliance'] });
  });

  it('gives a second unit without percent its own axis', () => {
    expect(axesFor([s('wo-raised', 'count'), s('maintenance-cost', 'money')])).toEqual({ left: ['wo-raised'], right: ['maintenance-cost'] });
  });
});

describe('toChartData', () => {
  it('pivots months into rows, one value per KPI, gaps kept as null', () => {
    const rows = toChartData({
      months: ['2026-10', '2026-11', '2026-12'],
      series: [s('wo-raised', 'count', [8, 6, 3]), s('mttr', 'hours', [5.3, 5.5, null])],
    });
    expect(rows).toEqual([
      { month: '2026-10', 'wo-raised': 8, mttr: 5.3 },
      { month: '2026-11', 'wo-raised': 6, mttr: 5.5 },
      { month: '2026-12', 'wo-raised': 3, mttr: null },
    ]);
  });

  it('labels the months with the given formatter', () => {
    expect(toChartData({ months: ['2026-10'], series: [s('downtime', 'hours', [16])] }, (m) => `M ${m}`)).toEqual([{ month: 'M 2026-10', downtime: 16 }]);
  });
});

describe('trendQuery', () => {
  it('sends at most ten keys, the months and the site when chosen', () => {
    const keys = Array.from({ length: 12 }, (_, i) => `k${i}`);
    expect(trendQuery(keys, 12, null)).toEqual({ keys: keys.slice(0, MAX_KPIS), months: 12, siteId: undefined });
    expect(trendQuery(['wo-raised'], 6, 'site-1')).toEqual({ keys: ['wo-raised'], months: 6, siteId: 'site-1' });
  });
});

describe('texts', () => {
  it('has every month choice in English and Arabic', () => {
    for (const m of MONTH_CHOICES) {
      expect((en.rep.kpis.range as Record<string, string>)[String(m)]).toBeTruthy();
      expect((ar.rep.kpis.range as Record<string, string>)[String(m)]).toBeTruthy();
    }
    expect(Object.keys(ar.rep.kpis).sort()).toEqual(Object.keys(en.rep.kpis).sort());
  });
});
