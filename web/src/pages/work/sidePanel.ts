import type { WorkOrderStatus } from '@/api/types';
import { P } from '@/auth/AuthContext';

/** The work-order list's side panel opens on wide screens only (ruling P5); below this a row click opens the full page. */
export const PANEL_MIN_WIDTH = 1200;

export const rowClickOpensPanel = (width: number): boolean => width >= PANEL_MIN_WIDTH;

export type NextAction = 'assign' | 'start' | 'complete' | 'open';

const ACTIVE: WorkOrderStatus[] = ['Open', 'InProgress', 'OnHold'];

/**
 * The one next step the side panel offers, following the same permissions as the full page: assign (unassigned, can edit),
 * start (open or held, can execute), complete (in progress, can execute), otherwise just open it. Finished work only opens.
 */
export function nextAction(w: { status: WorkOrderStatus; assignees: string[] }, can: (p: string) => boolean): NextAction {
  if (!ACTIVE.includes(w.status)) return 'open';
  if (w.assignees.length === 0 && can(P.woEdit)) return 'assign';
  if ((w.status === 'Open' || w.status === 'OnHold') && can(P.woExecute)) return 'start';
  if (w.status === 'InProgress' && can(P.woExecute)) return 'complete';
  return 'open';
}

export type RowDensity = 'compact' | 'comfortable';

const DENSITY_KEY = 'cmx.list.density';

/** The row height of the lists, remembered on this device; comfortable when nothing (or something unknown) is stored. */
export function rowDensity(): RowDensity {
  try { return localStorage.getItem(DENSITY_KEY) === 'compact' ? 'compact' : 'comfortable'; } catch { return 'comfortable'; }
}

export function setRowDensity(d: RowDensity): void {
  try { localStorage.setItem(DENSITY_KEY, d); } catch { /* private mode: the choice just isn't remembered */ }
}
