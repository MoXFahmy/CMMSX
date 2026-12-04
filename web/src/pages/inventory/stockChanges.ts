import { P } from '@/auth/AuthContext';
import type { StockFour } from './stockLevels';

/** Stock level changes (0.38.0): the shapes the server sends and what a person may do with one. */
export type ChangeStatus = 'Proposed' | 'Applied' | 'Rejected' | 'Withdrawn';
export const CHANGE_STATUSES: ChangeStatus[] = ['Proposed', 'Applied', 'Rejected', 'Withdrawn'];
export type LineResult = 'Pending' | 'Applied' | 'SkippedChanged' | 'SkippedGone';

export type StockChangeSummary = {
  id: string; number: string; status: ChangeStatus; proposedById: string; proposedByName: string; proposedAt: string; decidedById: string | null; decidedByName: string | null;
  decidedAt: string | null; note: string | null; rejectReason: string | null; lineCount: number;
};
export type StockChangeLine = {
  id: string; stockLevelId: string; partId: string; partNumber: string; partName: string; storeId: string; storeName: string; old: StockFour; new: StockFour;
  result: LineResult; valueBefore: number; valueAfter: number; stockoutsBefore: number | null; stockoutsAfter: number | null;
};
export type StockChange = StockChangeSummary & { lines: { total: number; rows: StockChangeLine[] } };
export type StockChangeList = { total: number; rows: StockChangeSummary[] };

/** Lines are paged 100 at a time by `?page=`. */
export const CHANGE_LINE_PAGE = 100;
export const CHANGE_LIST_PAGE = 100;

export type ChangeActions = { approve: boolean; reject: boolean; withdraw: boolean };

/**
 * What the person may do with a change. Only a Proposed change can be decided. Approve and reject need "Approve stock level changes" and are never the
 * proposer's own; withdraw is the proposer's, who needs "Manage inventory" (as proposing does).
 */
export function changeActions(change: { status: ChangeStatus; proposedById: string }, meId: string | undefined, can: (permission: string) => boolean): ChangeActions {
  const waiting = change.status === 'Proposed';
  const mine = !!meId && change.proposedById === meId;
  const decide = waiting && !mine && can(P.inventoryApproveLevels);
  return { approve: decide, reject: decide, withdraw: waiting && mine && can(P.inventoryManage) };
}

/** How many of the lines on screen ended each way (the figures above the lines of a decided change). */
export function resultCounts(lines: StockChangeLine[]): Record<LineResult, number> {
  const counts: Record<LineResult, number> = { Pending: 0, Applied: 0, SkippedChanged: 0, SkippedGone: 0 };
  for (const l of lines) counts[l.result]++;
  return counts;
}

/** Lines the reader cannot see (stores on other sites) are in the change's count but not in its lines. */
export const hiddenLines = (change: { lineCount: number; lines: { total: number } }): number => Math.max(0, change.lineCount - change.lines.total);
