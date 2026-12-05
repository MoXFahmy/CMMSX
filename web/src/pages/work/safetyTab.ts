import type { TFunction } from 'i18next';
import type { PermitTypeRow, SafetyIsolation, SafetyPermit, WorkOrderDetail, WorkOrderSafety, WorkOrderStatus, WorkOrderStep } from '@/api/types';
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

/** A lock can come off while it is on, checked or not: a try-out that failed or abandoned work must not need a check that never happened. */
export const canRemove = (r: LockTimes): boolean => lockState(r) === 'on' || lockState(r) === 'checked';

const lockOn = (r: LockTimes) => !!r.appliedAt && !r.removedAt;

/** The sign-off is due after the last removal: some removed lock is not signed off, and no lock is still on (the phone's rule). */
export const needsSignOff = (rows: LockTimes[]): boolean => !rows.some(lockOn) && rows.some((r) => r.removedAt && !r.signedOffAt);

/** What a permit request form holds. */
export type PermitRequestValues = {
  permitTypeId: string | null; description: string; holderEmployeeId: string | null; holderCompanyId: string | null; holderName: string; holderPhone: string;
};

/** The request's body: the holder employee (so the holder's rights and notices work), the company and the words, blanks sent as nothing. */
export const permitRequestBody = (v: PermitRequestValues) => ({
  permitTypeId: v.permitTypeId, description: v.description.trim() || null, holderEmployeeId: v.holderEmployeeId, holderCompanyId: v.holderCompanyId,
  holderName: v.holderName.trim() || null, holderPhone: v.holderPhone.trim() || null,
});

/** The type choices of a request: the active types, plus the requirement's own type when it has since been made inactive (it can still be asked for). */
export function permitTypeOptions(types: Pick<PermitTypeRow, 'id' | 'code' | 'name' | 'nameAr'>[], requiredId: string | undefined, requiredLabel: string | undefined): { value: string; label: string }[] {
  const options = types.map((p) => ({ value: p.id, label: `${p.code} · ${pick(p.name, p.nameAr)}` }));
  if (requiredId && !options.some((o) => o.value === requiredId)) options.push({ value: requiredId, label: requiredLabel ?? requiredId });
  return options;
}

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

/**
 * The Safety tab's "why blocked" box: the start reasons while the work can start (Open, On hold), the completion reasons under their own title while it
 * runs; nothing on finished work, or when nothing blocks.
 */
export function whyBlocked(status: WorkOrderStatus, gate: WorkOrderSafety['gate']): { title: string; lines: string[] } | null {
  const shown = status === 'Open' || status === 'OnHold' ? { title: 'safety.wo.whyBlocked', lines: gate.reasons }
    : status === 'InProgress' ? { title: 'safety.wo.beforeCompleting', lines: gate.completeReasons } : null;
  return shown && shown.lines.length > 0 ? shown : null;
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
