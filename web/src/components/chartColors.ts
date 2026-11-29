import type { AssetStatus } from '@/api/types';
import { assetTone, toneColor, type Tone } from './tones';

/** The current period (or the one value to read) in a quantity chart: the action colour, never a status colour. */
export const CHART_HIGHLIGHT = 'var(--cmx-action)';

/** The categorical chart palette (tokens.css `--cmx-chart-1..6`): clearly stepped lightness, muted hues, light and dark. */
const CHART = [1, 2, 3, 4, 5, 6].map((n) => `var(--cmx-chart-${n})`);
const NEUTRAL = 'var(--cmx-ink-2)';

/**
 * Series colours. One series is a quantity: a single neutral (pair it with `CHART_HIGHLIGHT` for the current period).
 * Several series are categories: the chart palette, cycling after six. Never a tone colour or the highlight.
 */
export function chartSeries(n: number): string[] {
  if (n === 1) return [NEUTRAL];
  return Array.from({ length: Math.max(0, n) }, (_, i) => CHART[i % CHART.length]);
}

/** A status breakdown slice or bar: the tone's strong colour. */
export const chartTone = (t: Tone): string => toneColor(t);

/** Grid and axis text for Mantine charts, from the tokens (so night shift follows). Spread onto a chart. */
export const chartTheme = { gridColor: 'var(--cmx-line)', textColor: 'var(--cmx-label)' } as const;

/** The asset-status donut: Active and Under repair use their tones; the three neutral statuses get three different greys so the slices stay apart. */
const NEUTRAL_ASSET: Partial<Record<AssetStatus, string>> = { Inactive: CHART[1], InStorage: CHART[2], Disposed: CHART[0] };
export const assetStatusChartColor = (s: AssetStatus): string => NEUTRAL_ASSET[s] ?? chartTone(assetTone(s));

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** Is a report's period label ("Nov 2026", "2026-11" or "2026") the current month or year? Used to highlight the current period. */
export function isCurrentPeriod(label: unknown, now: Date = new Date()): boolean {
  const s = String(label ?? '').trim();
  const y = now.getFullYear();
  const m = now.getMonth();
  return s === `${MONTHS[m]} ${y}` || s === `${y}-${String(m + 1).padStart(2, '0')}` || s === String(y);
}
