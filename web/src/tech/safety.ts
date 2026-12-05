import i18n from '@/i18n';
import { canRemove, lockState, nextLockAction, type LockState } from '@/pages/work/safetyTab';
import { SIGN_OFF_PURPOSE } from './outbox';
import type { TechIsolation, TechJob } from './types';

/*
 * Permits and lock-out on the phone (0.40.0). Pure rules over the job as the phone shows it (with the queued changes on top): the reasons
 * are the server's gate items (PermitGate.cs) worded in the phone's language, so a start or a completion the server would refuse is refused
 * here first, offline. The server stays the judge at sync.
 */

const item = (key: string, values: Record<string, string>) => i18n.t(`tech.safety.gate.item.${key}`, values);
const ms = (v?: string | null) => (v ? Date.parse(v) : NaN);
const LIVE = new Set(['Requested', 'Approved', 'Issued', 'Suspended']);

/** A lock is on when it was applied and not removed. */
const lockOn = (i: TechIsolation) => !!i.appliedAt && !i.removedAt;

/**
 * Why the permits don't allow a start at `now` (the time the button was pressed), one line per required type: none requested, requested or
 * approved but not issued, suspended, expired (Issued covers `issuedAt ≤ now < validTo`; without its times it covers nothing), or issued after now.
 */
export function permitGate(job: TechJob, now: Date): string[] {
  const t = now.getTime();
  const reasons: string[] = [];
  for (const r of job.requiredPermitTypes ?? []) {
    const p = (job.permits ?? []).find((x) => x.permitTypeId === r.id && LIVE.has(x.status));
    const v = { type: r.name, number: p?.number ?? '' };
    if (!p) { reasons.push(item('permitNone', v)); continue; }
    if (p.status === 'Requested') { reasons.push(item('permitRequested', v)); continue; }
    if (p.status === 'Approved') { reasons.push(item('permitApproved', v)); continue; }
    if (p.status === 'Suspended') { reasons.push(item('permitSuspended', v)); continue; }
    const from = ms(p.issuedAt);
    const to = ms(p.validTo);
    if (from <= t && t < to) continue;
    reasons.push(item(t < from ? 'permitLate' : 'permitExpired', v));
  }
  return reasons;
}

/** Why the locks don't allow a start at `now`: a row not applied, not checked, or already removed by then. */
export function lockStartBlock(job: TechJob, now: Date): string[] {
  const t = now.getTime();
  return (job.isolations ?? []).flatMap((i) => {
    const v = { code: i.code };
    if (!(ms(i.appliedAt) <= t)) return [item('lockNotApplied', v)];
    if (!(ms(i.verifiedAt) <= t)) return [item('lockNotChecked', v)];
    if (ms(i.removedAt) <= t) return [item('lockRemoved', v)];
    return [];
  });
}

/** Why the locks don't allow completing: every row needs a full cycle, and each line names the first step it lacks (B4). */
export function lockGate(job: TechJob): string[] {
  return (job.isolations ?? []).flatMap((i) => {
    const v = { code: i.code };
    if (!i.appliedAt) return [item('lockNeverApplied', v)];
    if (!i.verifiedAt) return [item('lockNotChecked', v)];
    if (!i.removedAt) return [item('lockStillOn', v)];
    if (!i.signedOffAt) return [item('lockNotSignedOff', v)];
    return [];
  });
}

/** Cancelling is refused while a lock is on or a permit is Issued or Suspended (B3). */
export function cancelBlocked(job: TechJob): boolean {
  return (job.isolations ?? []).some(lockOn) || (job.permits ?? []).some((p) => p.status === 'Issued' || p.status === 'Suspended');
}

/** Sign-off is due after the last removal: some removed lock has no sign-off yet and no lock is still on. */
export function signOffDue(job: TechJob): boolean {
  const rows = job.isolations ?? [];
  return !rows.some(lockOn) && rows.some((i) => !!i.removedAt && !i.signedOffAt);
}

/** The queued change that signs off the job's removed locks: one drawn signature (the picture goes with it), stamped on every removed, unsigned row. */
export const signOffChange = (workOrderId: string) =>
  ({ type: 'photo.add', workOrderId, payload: { kind: 'signature' as const, purpose: SIGN_OFF_PURPOSE } });

const times = (i: TechIsolation) => ({ appliedAt: i.appliedAt ?? null, verifiedAt: i.verifiedAt ?? null, removedAt: i.removedAt ?? null, signedOffAt: i.signedOffAt ?? null });
/** Where a lock is in its cycle, as the card names it, and the move it waits for (the web's rules, for a lock as the bundle sends it). */
export const lockStateOf = (i: TechIsolation): LockState => lockState(times(i));
export const nextActionOf = (i: TechIsolation) => nextLockAction(times(i));
/** A lock can come off while it is on, checked or not (a removal without a check stays allowed). */
export const canRemoveOf = (i: TechIsolation) => canRemove(times(i));

/** A lock goes on (again) when it was never applied or has been taken off; applying needs work that is Open, In progress or On hold. */
export const canApply = (job: Pick<TechJob, 'status'>, i: TechIsolation) =>
  ['Open', 'InProgress', 'OnHold'].includes(job.status) && (!i.appliedAt || !!i.removedAt);
