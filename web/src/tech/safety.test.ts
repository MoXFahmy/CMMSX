import { afterEach, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { canRemoveOf, cancelBlocked, lockGate, lockStartBlock, permitGate, signOffChange, signOffDue } from './safety';
import type { TechIsolation, TechJob, TechPermit } from './types';

const job = (extra: Partial<TechJob> = {}): TechJob => ({
  id: 'w1', number: 'WO-1', title: 'Pump', type: 'Corrective', priority: 'High', status: 'Open', siteId: 's', roundAssets: [], plannedParts: [], files: [],
  tasks: [], comments: [], myLabor: [], ...extra,
});
const now = new Date('2026-11-20T09:00:00Z');
const hot = { id: 'pt1', name: 'Hot work' };
const permit = (extra: Partial<TechPermit> = {}): TechPermit => ({ id: 'p1', number: 'PTW-00012', permitTypeId: 'pt1', typeName: 'Hot work', status: 'Issued',
  issuedAt: '2026-11-20T08:00:00Z', validTo: '2026-11-20T16:00:00Z', ...extra });
const lock = (extra: Partial<TechIsolation> = {}): TechIsolation => ({ id: 'i1', code: 'MCC-4', where: 'Panel 4', ...extra });

afterEach(() => { void i18n.changeLanguage('en'); });

describe('permitGate (start)', () => {
  it('lets a start through on a permit issued and valid now', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit()] }), now)).toEqual([]);
  });
  it('lets a start through when nothing is required, or the copy is from an older server', () => {
    expect(permitGate(job(), now)).toEqual([]);
    expect(permitGate(job({ permits: [permit({ status: 'Requested' })] }), now)).toEqual([]);
  });
  it('names the permit that is approved, not issued', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ status: 'Approved', issuedAt: null, validTo: null })] }), now))
      .toEqual(['Hot work: PTW-00012 is approved, not issued']);
  });
  it('words requested and suspended permits as the server does', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ status: 'Requested' })] }), now)).toEqual(['Hot work: PTW-00012 is requested, not issued']);
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ status: 'Suspended' })] }), now)).toEqual(['Hot work: PTW-00012 is suspended']);
  });
  it('says expired once the validity has passed, exactly at its end included', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ validTo: '2026-11-20T09:00:00Z' })] }), now)).toEqual(['Hot work: PTW-00012 has expired']);
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ validTo: '2026-11-20T08:59:00Z' })] }), now)).toEqual(['Hot work: PTW-00012 has expired']);
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ validTo: '2026-11-20T09:00:01Z' })] }), now)).toEqual([]);
  });
  it('passes a start exactly at the issue time, and refuses one before it', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ issuedAt: '2026-11-20T09:00:00Z' })] }), now)).toEqual([]);
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ issuedAt: '2026-11-20T09:05:00Z' })] }), now)).toEqual(['Hot work: PTW-00012 was issued after this start']);
  });
  it('fails closed on an issued permit without its times', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ validTo: null })] }), now)).toEqual(['Hot work: PTW-00012 has expired']);
  });
  it('says no permit was requested for a required type, and ignores a closed or cancelled one', () => {
    expect(permitGate(job({ requiredPermitTypes: [hot] }), now)).toEqual(['Hot work: no permit requested']);
    expect(permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ status: 'Closed' }), permit({ id: 'p2', number: 'PTW-00013', status: 'Cancelled' })] }), now))
      .toEqual(['Hot work: no permit requested']);
  });
  it('lists every required type that is short, in order', () => {
    const r = permitGate(job({ requiredPermitTypes: [hot, { id: 'pt2', name: 'Electrical work' }], permits: [permit()] }), now);
    expect(r).toEqual(['Electrical work: no permit requested']);
  });
  it('matches a required type to its permit by id, even when two types share a name', () => {
    const twin = { id: 'pt9', name: 'Hot work' };
    const r = permitGate(job({ requiredPermitTypes: [hot, twin], permits: [permit()] }), now);
    expect(r).toEqual(['Hot work: no permit requested']);
    expect(permitGate(job({ requiredPermitTypes: [twin], permits: [permit({ id: 'p2', number: 'PTW-00013', permitTypeId: 'pt9', status: 'Approved' })] }), now))
      .toEqual(['Hot work: PTW-00013 is approved, not issued']);
  });
  it('speaks Arabic in an Arabic phone', async () => {
    await i18n.changeLanguage('ar');
    const r = permitGate(job({ requiredPermitTypes: [hot], permits: [permit({ status: 'Approved' })] }), now);
    expect(r).toEqual(['Hot work: التصريح PTW-00012 معتمد ولم يُصدر']);
  });
});

describe('lockStartBlock (start)', () => {
  it('has no reasons for a row applied and checked by now', () => {
    expect(lockStartBlock(job({ isolations: [lock({ appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:10:00Z' })] }), now)).toEqual([]);
  });
  it('names a row not applied, not checked, and removed', () => {
    const j = job({ isolations: [
      lock({ id: 'a', code: 'A' }),
      lock({ id: 'b', code: 'B', appliedAt: '2026-11-20T08:00:00Z' }),
      lock({ id: 'c', code: 'C', appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:05:00Z', removedAt: '2026-11-20T08:30:00Z' }),
    ] });
    expect(lockStartBlock(j, now)).toEqual(['A: not applied', 'B: not checked', 'C: removed']);
  });
  it('counts a lock applied or checked after the start as not yet', () => {
    expect(lockStartBlock(job({ isolations: [lock({ code: 'A', appliedAt: '2026-11-20T09:30:00Z', verifiedAt: '2026-11-20T09:40:00Z' })] }), now)).toEqual(['A: not applied']);
    expect(lockStartBlock(job({ isolations: [lock({ code: 'A', appliedAt: '2026-11-20T08:30:00Z', verifiedAt: '2026-11-20T09:40:00Z' })] }), now)).toEqual(['A: not checked']);
  });
});

describe('lockGate (complete)', () => {
  it('has no reasons for a full cycle', () => {
    expect(lockGate(job({ isolations: [lock({ appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:05:00Z', removedAt: '2026-11-20T08:50:00Z', signedOffAt: '2026-11-20T08:55:00Z' })] }))).toEqual([]);
    expect(lockGate(job())).toEqual([]);
  });
  it('names the first step each row still lacks', () => {
    const j = job({ isolations: [
      lock({ id: 'a', code: 'A' }),
      lock({ id: 'b', code: 'B', appliedAt: '2026-11-20T08:00:00Z' }),
      lock({ id: 'c', code: 'C', appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:05:00Z' }),
      lock({ id: 'd', code: 'D', appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:05:00Z', removedAt: '2026-11-20T08:50:00Z' }),
    ] });
    expect(lockGate(j)).toEqual(['A: never applied', 'B: not checked', 'C: still on', 'D: removal not signed off']);
  });
});

describe('cancelBlocked', () => {
  it('is true with a lock on', () => {
    expect(cancelBlocked(job({ isolations: [lock({ appliedAt: '2026-11-20T08:00:00Z' })] }))).toBe(true);
  });
  it('is true with a permit issued or suspended', () => {
    expect(cancelBlocked(job({ permits: [permit({ status: 'Suspended' })] }))).toBe(true);
    expect(cancelBlocked(job({ permits: [permit()] }))).toBe(true);
  });
  it('is false otherwise', () => {
    expect(cancelBlocked(job())).toBe(false);
    expect(cancelBlocked(job({ permits: [permit({ status: 'Requested' }), permit({ id: 'p2', status: 'Closed' })],
      isolations: [lock(), lock({ id: 'i2', appliedAt: '2026-11-20T08:00:00Z', removedAt: '2026-11-20T08:30:00Z' })] }))).toBe(false);
  });
});

describe('taking a lock off', () => {
  it('is offered while the lock is on, checked or not, and never before it is on or after it came off', () => {
    expect(canRemoveOf(lock())).toBe(false);
    expect(canRemoveOf(lock({ appliedAt: '2026-11-20T08:00:00Z' }))).toBe(true);
    expect(canRemoveOf(lock({ appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:05:00Z' }))).toBe(true);
    expect(canRemoveOf(lock({ appliedAt: '2026-11-20T08:00:00Z', removedAt: '2026-11-20T08:50:00Z' }))).toBe(false);
  });
});

describe('sign-off', () => {
  const removed = { appliedAt: '2026-11-20T08:00:00Z', verifiedAt: '2026-11-20T08:05:00Z', removedAt: '2026-11-20T08:50:00Z' };
  it('is due after the last removal while a removed lock is unsigned', () => {
    expect(signOffDue(job({ isolations: [lock(removed)] }))).toBe(true);
    expect(signOffDue(job({ isolations: [lock(removed), lock({ id: 'i2', code: 'B' })] }))).toBe(true);
  });
  it('is not due while a lock is still on, or when every removed lock is signed', () => {
    expect(signOffDue(job({ isolations: [lock(removed), lock({ id: 'i2', appliedAt: '2026-11-20T08:00:00Z' })] }))).toBe(false);
    expect(signOffDue(job({ isolations: [lock({ ...removed, signedOffAt: '2026-11-20T08:55:00Z' })] }))).toBe(false);
    expect(signOffDue(job())).toBe(false);
  });
  it('is a signature file carrying its purpose', () => {
    expect(signOffChange('w1')).toEqual({ type: 'photo.add', workOrderId: 'w1', payload: { kind: 'signature', purpose: 'isolations-removed' } });
  });
});
