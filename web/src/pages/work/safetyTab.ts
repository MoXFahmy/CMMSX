import type { TFunction } from 'i18next';
import type { SafetyIsolation, SafetyPermit, WorkOrderDetail, WorkOrderStatus, WorkOrderStep } from '@/api/types';
import { pick } from '@/components/bilingual';
import { answered, failed } from '@/components/measure';
import type { Tone } from '@/components/tones';

/** Where a lock stands in its current cycle (0.40.0). */
export type LockState = 'planned' | 'on' | 'checked' | 'removed' | 'signedOff';
export type LockTimes = Pick<SafetyIsolation, 'appliedAt' | 'verifiedAt' | 'removedAt' | 'signedOffAt'>;

export function lockState(r: LockTimes): LockState {
  if (r.signedOffAt) return 'signedOff';
  if (r.removedAt) return 'removed';
  if (r.verifiedAt) return 'checked';
  if (r.appliedAt) return 'on';
  return 'planned';
}

/** The move a lock waits for: put it on, check it, take it off. A removed lock waits for the sign-off, which covers every removed lock at once. */
export function nextLockAction(r: LockTimes): 'apply' | 'verify' | 'remove' | null {
  switch (lockState(r)) {
    case 'planned': return 'apply';
    case 'on': return 'verify';
    case 'checked': return 'remove';
    default: return null;
  }
}

/** A lock that came off can go on again: the server starts a new cycle on the same row. */
export const canLockAgain = (r: LockTimes): boolean => lockState(r) === 'removed' || lockState(r) === 'signedOff';

/** True while a lock is off and its removal is not signed off. */
export const needsSignOff = (rows: LockTimes[]): boolean => rows.some((r) => r.removedAt && !r.signedOffAt);

/** The first contractor company of the work order: who a permit request names as holder until someone changes it. */
export function firstContractor(wo: Pick<WorkOrderDetail, 'contractors'>): { companyId: string; name: string } | null {
  const c = (wo.contractors ?? [])[0];
  return c ? { companyId: c.supplierId, name: c.companyName } : null;
}

/** B2: a permit type or an isolation point added to work in progress puts it on hold until they are in place; a hazard never does. */
export const addWarns = (wo: Pick<WorkOrderDetail, 'status'>, kind: 'hazard' | 'permitType' | 'isolationPoint'): boolean => kind !== 'hazard' && wo.status === 'InProgress';

/** Requested, Approved, Issued or Suspended. */
export const isLivePermit = (p: Pick<SafetyPermit, 'status'>): boolean => p.status !== 'Closed' && p.status !== 'Cancelled';

/** "Expired" is not stored: an Issued permit past its end shows so until the sweep suspends it. */
export const permitShown = (p: Pick<SafetyPermit, 'status' | 'validTo'>, now: Date): 'Expired' | SafetyPermit['status'] =>
  p.status === 'Issued' && p.validTo && new Date(p.validTo) <= now ? 'Expired' : p.status;

/** The safety steps a start still waits for (0.13.0): the ones without an asset that are unanswered or failed. */
const openSteps = (tasks: WorkOrderStep[]) => tasks.filter((s) => s.beforeStart && !s.assetId && (!answered(s) || failed(s)));

/**
 * Why a move is not offered, one line each: a start from Open or On hold lists the gate's permit and lock reasons, then the 0.13.0 safety steps that
 * are still open; a completion lists what its gate still needs. A reopen is never blocked here: permits and locks put it On hold (B1).
 */
export function blockLines(w: Pick<WorkOrderDetail, 'status' | 'tasks' | 'safety'>, to: WorkOrderStatus, t: TFunction): string[] {
  if (to === 'Completed') return w.safety?.gate.completeReasons ?? [];
  if (to !== 'InProgress' || (w.status !== 'Open' && w.status !== 'OnHold')) return [];
  return [...(w.safety?.gate.reasons ?? []), ...openSteps(w.tasks ?? []).map((s) => t('safety.gate.openStep', { step: pick(s.description, s.descriptionAr) }))];
}

/** A move asked InProgress that the server answered OnHold: permits or locks were not ready for a reopen (B1). */
export const movedOnHold = (asked: WorkOrderStatus, answer: { status?: string } | null | undefined): boolean => asked === 'InProgress' && answer?.status === 'OnHold';

/** A duplicate's steps: the source's, in order, without the hazard steps (the copied plan adds each hazard once). */
export const duplicateSteps = (tasks: WorkOrderStep[]): string[] =>
  [...tasks].filter((x) => !x.hazardId).sort((a, b) => a.sequence - b.sequence).map((x) => x.description);

export { heldReason } from '@/components/heldReason';

// ---- Tones (the status chips) ----

/** A permit's chip: never colour alone, the word comes with it. */
export const permitTone = (shown: ReturnType<typeof permitShown>): Tone =>
  ({ Requested: 'open', Approved: 'caution', Issued: 'running', Suspended: 'warning', Expired: 'stopped', Closed: 'done', Cancelled: 'neutral' } as const)[shown];

/** A lock's chip: on is a hazard held back, checked is safe to work, taken off waits for its sign-off. */
export const lockTone = (s: LockState): Tone => ({ planned: 'open', on: 'warning', checked: 'running', removed: 'caution', signedOff: 'done' } as const)[s];
