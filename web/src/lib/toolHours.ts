/**
 * The hours a tool's return starts with (0.41.0): the server's rule (ToolRules.DefaultHours, Core/Inventory/ToolRules.cs) in the organization's zone. One copy, used
 * by the web's return dialog and the phone, so what each proposes is what the server would work out.
 */

const QUARTER_MS = 15 * 60 * 1000;
const MAX_HOURS_PER_DAY = 12;

/** The time a tool was out in hours, rounded up to the next quarter hour; 0 when it came back at or before it went out. */
export function timeOutHours(outAt: string, backAt: string): number {
  const ms = new Date(backAt).getTime() - new Date(outAt).getTime();
  return ms > 0 ? Math.ceil(ms / QUARTER_MS) * 0.25 : 0;
}

/** The calendar day of a moment in a zone, as a day number (so two moments can be counted in days). */
function dayNumber(iso: string, zone: string): number {
  let text: string;
  // An unknown zone name falls back to the reader's own, as zoned.ts does, instead of throwing while the dialog draws.
  try { text = new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(iso)); }
  catch { text = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(iso)); }
  const [y, m, d] = text.split('-').map(Number);
  return Math.round(Date.UTC(y, m - 1, d) / 86_400_000);
}

/** The hours a return starts with: the time out, capped at 12 hours for each calendar day (in the zone) from the out day to the back day, both included. */
export function defaultReturnHours(outAt: string, now: string, zone: string): number {
  const out = timeOutHours(outAt, now);
  if (out === 0) return 0;
  const days = dayNumber(now, zone) - dayNumber(outAt, zone) + 1;
  return Math.min(out, MAX_HOURS_PER_DAY * days);
}
