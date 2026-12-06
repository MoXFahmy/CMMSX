import type { Tone } from '@/components/tones';
import { defaultReturnHours } from '@/pages/work/tools';

/**
 * The Inventory › Tools page (0.41.0): the states a tool unit shows in, the filters, what a row offers and the small rules for the unit's card and the
 * make-unit picker. The dialogs themselves are shared with the work order's Tools tab (components/tools).
 */

export type ToolState = 'inCrib' | 'out' | 'overdue' | 'atRepair' | 'lost';
export const TOOL_STATES: readonly ToolState[] = ['inCrib', 'out', 'overdue', 'atRepair', 'lost'];

/** One row of `GET /tools`: a tool unit, its worked-out state, where it is or who holds it. */
export type ToolRow = {
  unitId: string; partId: string; partNumber: string; partName: string; unitNumber: string; serialNumber?: string | null;
  storeId?: string | null; storeCode?: string | null; storeName?: string | null; state: ToolState;
  holder?: string | null; employeeId?: string | null; workOrderId?: string | null; workOrderNumber?: string | null;
  outAt?: string | null; dueBackAt?: string | null; lostAt?: string | null; checkoutId?: string | null;
};

type Say = (key: string, options?: Record<string, unknown>) => string;

/** The state in the reader's language: In the crib, Out, Overdue, At repair, Lost (في المخزن، مصروفة، متأخرة، في الإصلاح، مفقودة). */
export const stateLabel = (state: ToolState, t: Say): string => t(`qual.tools.state.${state}`);

/** The status chip's tone: green in the crib, grey out, red overdue, orange at repair, plain when lost. */
export const stateTone = (state: ToolState): Tone =>
  state === 'inCrib' ? 'done' : state === 'out' ? 'open' : state === 'overdue' ? 'stopped' : state === 'atRepair' ? 'warning' : 'neutral';

/** The state the address asks for (`?state=overdue`, which the bell links to); anything else is no filter. */
export const toolsStateParam = (value: string | null | undefined): ToolState | undefined => TOOL_STATES.find((s) => s === value);

export type ToolFilters = { storeId?: string | null; state?: string | null; partId?: string | null };

/** The rows that match every filter that is set. */
export function filterRows(rows: ToolRow[], f: ToolFilters): ToolRow[] {
  return rows.filter((r) => (!f.storeId || r.storeId === f.storeId) && (!f.state || r.state === f.state) && (!f.partId || r.partId === f.partId));
}

/** The hours a return starts with: the server's rule (quarter hours, 12 h for each calendar day in the organization's zone), from the time the row went out. */
export const returnHoursDefault = (row: Pick<ToolRow, 'outAt'>, now: string, zone: string): number => (row.outAt ? defaultReturnHours(row.outAt, now, zone) : 0);

/** What a row offers a person who may transact: check out a tool in the crib; return or mark lost one that is out (it needs its checkout). */
export function toolActions(row: Pick<ToolRow, 'state' | 'checkoutId'>, canTransact: boolean): ('checkout' | 'return' | 'lost')[] {
  if (!canTransact) return [];
  if (row.state === 'inCrib') return ['checkout'];
  return (row.state === 'out' || row.state === 'overdue') && row.checkoutId ? ['return', 'lost'] : [];
}

/** A unit's card shows its checkouts only when the unit is a tool's. */
export const showCheckouts = (unit: { isTool?: boolean }): boolean => unit.isTool === true;

/** The make-unit picker leaves out tool parts: a tool is never fitted to an asset. */
export const makeUnitParts = <T extends { isTool?: boolean }>(parts: T[]): T[] => parts.filter((p) => !p.isTool);

/** One checkout of a unit (`GET /tools/units/{id}/checkouts`), newest first. */
export type UnitCheckout = {
  id: string; employeeId?: string | null; employeeName?: string | null; workOrderId?: string | null; workOrderNumber?: string | null;
  outAt: string; outByName?: string | null; dueBackAt: string; returnedAt?: string | null; returnedByName?: string | null; lostAt?: string | null;
  hours?: number | null; rate: number; charge?: number | null; notes?: string | null; state: 'out' | 'overdue' | 'returned' | 'lost'; rowVersion: string;
};

/** A checkout's state in the reader's language: the tool states, and Returned for one that came back. */
export const checkoutStateLabel = (state: UnitCheckout['state'], t: Say): string => (state === 'returned' ? t('qual.tools.returnedState') : stateLabel(state, t));

/** The tone of a checkout's chip: a returned one is quiet. */
export const checkoutStateTone = (state: UnitCheckout['state']): Tone => (state === 'returned' ? 'done' : stateTone(state));

/** A checkout still open (out or overdue) can be returned or marked lost by a person who may transact. */
export const canCloseCheckout = (c: Pick<UnitCheckout, 'state'>, canTransact: boolean): boolean => canTransact && (c.state === 'out' || c.state === 'overdue');
