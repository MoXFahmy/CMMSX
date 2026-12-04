/** KPI trends (0.36.0): the shapes the server sends and the small rules the page and chart follow. */

export type KpiUnit = 'count' | 'percent' | 'hours' | 'money';

/** A KPI the person may see; its name is already in their language. */
export interface KpiDef { key: string; name: string; unit: KpiUnit }

/** One KPI's figure per month, in the order of `KpiTrend.months`; null where its report shows no figure. */
export interface KpiSeries { key: string; name: string; unit: KpiUnit; values: (number | null)[] }

/** Months as "yyyy-MM", oldest first, ending with the current one. */
export interface KpiTrend { months: string[]; series: KpiSeries[] }

/** The server takes 1 to 10 KPIs. */
export const MAX_KPIS = 10;

/** The periods a person can pick, in months (the server takes 3 to 24). */
export const MONTH_CHOICES = [3, 6, 12, 24] as const;

/** What the page opens on when nothing is chosen yet: work raised against work completed. */
export const DEFAULT_KPIS = ['wo-raised', 'wo-completed'];

export interface Axes { left: string[]; right: string[] }

/**
 * Which KPIs go on which value axis. One unit: one axis. Two or more: percent goes on a second (right) axis next to the others; with no
 * percent, the KPIs whose unit differs from the first one's go there. So a count is never read against a percent's scale.
 */
export function axesFor(series: Pick<KpiSeries, 'key' | 'unit'>[]): Axes {
  const units = new Set(series.map((x) => x.unit));
  if (units.size <= 1) return { left: series.map((x) => x.key), right: [] };
  const second = units.has('percent') ? (u: KpiUnit) => u === 'percent' : (u: KpiUnit) => u !== series[0].unit;
  return { left: series.filter((x) => !second(x.unit)).map((x) => x.key), right: series.filter((x) => second(x.unit)).map((x) => x.key) };
}

export type ChartRow = { month: string } & Record<string, number | string | null>;

/** One chart row per month with each KPI's figure under its key; a missing figure stays null (a gap in the line, not a zero). */
export function toChartData(trend: KpiTrend, label: (month: string) => string = (m) => m): ChartRow[] {
  return trend.months.map((m, i) => {
    const row: ChartRow = { month: label(m) };
    for (const s of trend.series) row[s.key] = s.values[i] ?? null;
    return row;
  });
}

/** The trend request's query: at most ten keys (joined with commas by the client), the months and the site when one is chosen. */
export function trendQuery(keys: string[], months: number, siteId: string | null) {
  return { keys: keys.slice(0, MAX_KPIS), months, siteId: siteId || undefined };
}
