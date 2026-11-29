import type { AssetStatus } from '@/api/types';
import { assetTone, toneColor, type Tone } from './tones';

/** The current period (or the one value to read) in a quantity chart: the action colour, never a status colour. */
export const CHART_HIGHLIGHT = 'var(--cmx-action)';

/** Neutral ramp for quantities and for series that carry no status meaning (darkest first). */
const NEUTRALS = ['var(--cmx-ink-2)', 'var(--cmx-label)', 'var(--cmx-control-border)', 'var(--cmx-neutral)', 'var(--cmx-waiting)', 'var(--cmx-line)', 'var(--cmx-open)'];

/** `n` neutral series colours (greys from the tokens); after the ramp runs out it cycles. Never a tone colour or the highlight. */
export function chartSeries(n: number): string[] {
  return Array.from({ length: Math.max(0, n) }, (_, i) => NEUTRALS[i % NEUTRALS.length]);
}

/** A status breakdown slice or bar: the tone's strong colour. */
export const chartTone = (t: Tone): string => toneColor(t);

/** Grid and axis text for Mantine charts, from the tokens (so night shift follows). Spread onto a chart. */
export const chartTheme = { gridColor: 'var(--cmx-line)', textColor: 'var(--cmx-label)' } as const;

/** The asset-status donut: Active and Under repair use their tones; the three neutral statuses get three different greys so the slices stay apart. */
const NEUTRAL_ASSET: Partial<Record<AssetStatus, string>> = { Inactive: NEUTRALS[1], InStorage: NEUTRALS[2], Disposed: NEUTRALS[0] };
export const assetStatusChartColor = (s: AssetStatus): string => NEUTRAL_ASSET[s] ?? chartTone(assetTone(s));

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** Is a report's period label ("Nov 2026", "2026-11" or "2026") the current month or year? Used to highlight the current period. */
export function isCurrentPeriod(label: unknown, now: Date = new Date()): boolean {
  const s = String(label ?? '').trim();
  const y = now.getFullYear();
  const m = now.getMonth();
  return s === `${MONTHS[m]} ${y}` || s === `${y}-${String(m + 1).padStart(2, '0')}` || s === String(y);
}
