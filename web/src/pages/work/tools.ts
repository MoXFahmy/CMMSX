/**
 * Tools on the work order (0.41.0): planned tool cost, which cost lines come from a tool, and the hours a return starts with: the server's rule
 * (ToolRules.DefaultHours) in the organization's time zone, so what the dialog proposes is what the server would work out.
 */

export type PlannedToolLine = {
  id: string; partId: string; partNumber: string; partName: string; storeId: string | null; storeCode: string | null; quantity: number; plannedHours: number | null;
  rate: number; plannedCost: number; shortage: string | null; notes: string | null;
};
export type ToolOut = { workOrderId: string; checkoutId: string; unitId: string; unitNumber: string; partName: string; employeeName: string | null; outAt: string; dueBackAt: string };
export type ToolBack = {
  checkoutId: string; unitId: string; unitNumber: string; partName: string; employeeName: string | null; outAt: string; returnedAt: string | null; lostAt: string | null;
  hours: number | null; rate: number; charge: number | null; rowVersion: string;
};
export type WorkOrderTools = { planned: PlannedToolLine[]; out: ToolOut[]; returned: ToolBack[] };

/** Planned hours × quantity × the part's hourly rate, added up (to two places, as the server does). */
export function plannedToolCost(lines: { plannedHours?: number | null; quantity: number; rate: number }[]): number {
  return Math.round(lines.reduce((a, l) => a + (l.plannedHours ?? 0) * l.quantity * l.rate, 0) * 100) / 100;
}

/** A cost line that comes from returning a tool: it can't be edited or deleted from the costs list. */
export const isToolCost = (cost: { toolCheckoutId?: string | null }): boolean => !!cost.toolCheckoutId;

/** The shortage sentences of planned lines (already in the reader's language), shown in amber and never blocking. */
export const shortageTexts = (lines: { shortage?: string | null }[]): string[] => lines.map((l) => l.shortage).filter((s): s is string => !!s);

const QUARTER_MS = 15 * 60 * 1000;
const MAX_HOURS_PER_DAY = 12;

/** The time a tool was out in hours, rounded up to the next quarter hour; 0 when it came back at or before it went out. */
export function timeOutHours(outAt: string, backAt: string): number {
  const ms = new Date(backAt).getTime() - new Date(outAt).getTime();
  return ms > 0 ? Math.ceil(ms / QUARTER_MS) * 0.25 : 0;
}

/** The calendar day of a moment in a zone, as a day number (so two moments can be counted in days). */
function dayNumber(iso: string, zone: string): number {
  const [y, m, d] = new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(iso)).split('-').map(Number);
  return Math.round(Date.UTC(y, m - 1, d) / 86_400_000);
}

/** The hours a return starts with: the time out, capped at 12 hours for each calendar day (in the zone) from the out day to the back day, both included. */
export function defaultReturnHours(outAt: string, now: string, zone: string): number {
  const out = timeOutHours(outAt, now);
  if (out === 0) return 0;
  const days = dayNumber(now, zone) - dayNumber(outAt, zone) + 1;
  return Math.min(out, MAX_HOURS_PER_DAY * days);
}

/** The most hours a return may record: the time the tool was out. */
export const hoursAllowed = (hours: number, outAt: string, now: string): boolean => hours >= 0 && Number.isInteger(hours * 4) && hours <= timeOutHours(outAt, now);

// ---------------- Bodies ----------------

/** A checkout from the job: to a person, the job or both; due back left empty is the server's default (end of the day). */
export const checkoutBody = (v: { employeeId: string | null; workOrderId: string | null; dueBackAt: string | null; notes: string }) =>
  ({ employeeId: v.employeeId, workOrderId: v.workOrderId, dueBackAt: v.dueBackAt, notes: v.notes.trim() || null });

export const returnBody = (v: { hours: number | ''; notes: string }, rowVersion?: string) =>
  ({ hours: v.hours === '' ? null : v.hours, notes: v.notes.trim() || null, rowVersion });

/** The tool units in the crib a job's checkout can pick from. */
export type ToolUnitRow = { unitId: string; partId: string; partNumber: string; partName: string; unitNumber: string; serialNumber?: string | null; state: string; storeCode?: string | null };
export const unitOptions = (units: ToolUnitRow[] | undefined) =>
  (units ?? []).filter((u) => u.state === 'inCrib').map((u) => ({ value: u.unitId, label: `${u.partNumber} · ${u.partName} · ${u.unitNumber}${u.storeCode ? ` (${u.storeCode})` : ''}` }));
