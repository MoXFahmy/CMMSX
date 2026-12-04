import type { HealthMapCell, HealthQueueKey, RiskBand } from '@/api/types';

/** The four tabs of the Asset health page, in order. */
export const HEALTH_TABS = ['heatmap', 'list', 'trend', 'quality'] as const;
export type HealthTab = (typeof HEALTH_TABS)[number];

/** The data-quality queues, in the server's order. */
export const QUEUES: HealthQueueKey[] = ['no-install-date', 'no-expected-life', 'not-assessed', 'missing-specifications', 'below-what-stops'];

/** The tab an address names (`?tab=`); anything else is the heat map. */
export const tabOf = (v: string | null | undefined): HealthTab => (HEALTH_TABS as readonly string[]).includes(v ?? '') ? (v as HealthTab) : 'heatmap';
/** The queue an address names (`?queue=`); anything else is the first queue. */
export const queueOf = (v: string | null | undefined): HealthQueueKey => (QUEUES as string[]).includes(v ?? '') ? (v as HealthQueueKey) : 'no-install-date';

/** The page's own address: the ranked list at one cell of the map, and one data-quality queue (R20: the asset's Health tab links here too). */
export const listLink = (consequence: number, likelihood: number) => `/assets/health?tab=list&consequence=${consequence}&likelihood=${likelihood}`;
export const queueLink = (queue: HealthQueueKey) => `/assets/health?tab=quality&queue=${queue}`;

/** Risk bands by the product consequence x likelihood: up to 4 low, 5 to 9 medium, 10 to 14 high, 15 and over very high (the same cut points as the server). */
export function cellRiskBand(consequence: number, likelihood: number): RiskBand {
  const p = consequence * likelihood;
  return p <= 4 ? 'low' : p <= 9 ? 'medium' : p <= 14 ? 'high' : 'veryHigh';
}

/** The map as a 5 x 5 grid of counts: row 0 is likelihood 5 (the top), row 4 likelihood 1; column 0 is consequence 1, column 4 consequence 5. A cell outside 1 to 5 is left out. */
export function gridOf(map: { cells: readonly HealthMapCell[] }): number[][] {
  const grid = Array.from({ length: 5 }, () => Array<number>(5).fill(0));
  for (const c of map.cells) {
    if (!Number.isInteger(c.consequence) || !Number.isInteger(c.likelihood) || c.consequence < 1 || c.consequence > 5 || c.likelihood < 1 || c.likelihood > 5) continue;
    grid[5 - c.likelihood][c.consequence - 1] += c.count;
  }
  return grid;
}

/** The trend chart's value axes. The count axis is the chart's left one and the average-health axis (0 to 100) its right one; right to left the chart's own axes swap sides (chartDirection), so the right one moves to the left, as the KPI chart does. */
export function trendRightAxis(dir: 'ltr' | 'rtl') {
  return dir === 'rtl'
    ? { domain: [0, 100] as [number, number], orientation: 'left' as const, tick: { transform: 'translate(-10, 0)', fontSize: 12, fill: 'currentColor' } }
    : { domain: [0, 100] as [number, number] };
}
