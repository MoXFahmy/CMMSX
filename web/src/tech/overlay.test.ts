import { describe, expect, it } from 'vitest';
import { stillShown, unitsWithQueued, withQueued } from './overlay';
import { signOffChange } from './safety';
import type { QueuedChange } from './outbox';
import type { StockUnit, TechJob } from './types';

const job: TechJob = {
  id: 'w1', number: 'WO-1', title: 'Pump', type: 'Corrective', priority: 'High', status: 'Open', siteId: 's', roundAssets: [], plannedParts: [], files: [],
  tasks: [{ id: 't1', sequence: 1, description: 'Check oil', isDone: false }], comments: [], myLabor: [],
};
const q = (seq: number, type: string, payload: unknown, extra: Partial<QueuedChange> = {}): QueuedChange =>
  ({ clientId: `c${seq}`, userId: 'u', seq, at: '2026-11-20T08:00:00Z', type, workOrderId: 'w1', payload, state: 'waiting', tries: 0, ...extra });

describe('withQueued', () => {
  it('shows parts used and given back at once, so nobody marks them used twice', () => {
    const lines = { ...job, plannedLines: [{ id: 'l1', partId: 'p1', storeId: 's1', quantity: 5, issued: 1 }], usedParts: [] };
    const j = withQueued(lines, [
      q(1, 'part.use', { partId: 'p1', storeId: 's1', quantity: 2, lineId: 'l1' }),
      q(2, 'part.use', { partId: 'p2', storeId: 's1', quantity: 3 }),
      q(3, 'part.return', { partId: 'p2', storeId: 's1', quantity: 1 }),
      q(4, 'stock.issue', { partId: 'p1', storeId: 's1', quantity: 1, workOrderId: 'w1' }),
      q(5, 'part.return', { partId: 'p1', storeId: 's1', quantity: 1 }),
    ]);
    expect(j.plannedLines![0].issued).toBe(3);
    expect(j.usedParts).toEqual([{ partId: 'p2', storeId: 's1', issued: 2 }]);
  });

  it('shows parts as asked for, not used, for people who may not issue stock', () => {
    const lines = { ...job, plannedLines: [{ id: 'l1', partId: 'p1', storeId: 's1', quantity: 1, issued: 0 }] };
    const j = withQueued(lines, [
      q(1, 'part.use', { partId: 'p1', storeId: 's1', quantity: 2, lineId: 'l1' }),
      q(2, 'part.use', { partId: 'p2', storeId: 's1', quantity: 1 }),
    ], { canIssue: false });
    expect(j.plannedLines!.map((l) => [l.partId, l.quantity, l.issued])).toEqual([['p1', 2, 0], ['p2', 1, 0]]);
    expect(j.usedParts ?? []).toEqual([]);
  });

  it('shows waiting changes on the job at once', () => {
    const j = withQueued(job, [
      q(1, 'task.update', { taskId: 't1', isDone: true, reading: '42' }),
      q(2, 'labor.add', { workDate: '2026-11-20', hours: 2, overtimeHours: 0 }),
      q(3, 'status.change', { status: 'InProgress' }),
      q(4, 'photo.add', { kind: 'photo' }, { fileKey: 'f' }),
      q(5, 'photo.add', { kind: 'signature' }, { fileKey: 'g' }),
    ]);
    expect(j.tasks[0]).toMatchObject({ isDone: true, reading: '42' });
    expect(j.myLabor[0].hours).toBe(2);
    expect(j.status).toBe('InProgress');
    expect([j.pendingPhotos, j.pendingSignatures]).toEqual([1, 1]);
  });

  it('shows typed answers with their level, and photos waiting on a step', () => {
    const typed: TechJob = { ...job, tasks: [
      { id: 't1', sequence: 1, description: 'Temp', isDone: false, type: 'Number', measurementPointId: 'p1' },
      { id: 't2', sequence: 2, description: 'Belt', isDone: false, type: 'Check' },
      { id: 't3', sequence: 3, description: 'Notes', isDone: false, type: 'Text' },
    ] };
    const j = withQueued(typed, [
      q(1, 'task.update', { taskId: 't1', value: 33 }), q(2, 'task.update', { taskId: 't2', answer: 'NotOk' }), q(3, 'task.update', { taskId: 't3', text: 'worn' }),
      q(4, 'photo.add', { kind: 'photo', taskId: 't2' }, { fileKey: 'f' }),
    ], { points: [{ id: 'p1', alarmHigh: 32 }] });
    expect(j.tasks[0]).toMatchObject({ value: 33, isDone: true, level: 'AlarmHigh' });
    expect(j.tasks[1]).toMatchObject({ answer: 'NotOk', isDone: true });
    expect(j.tasks[2]).toMatchObject({ textValue: 'worn', isDone: true });
    expect(j.stepPhotos).toEqual({ t2: 1 });
    const cleared = withQueued(typed, [q(1, 'task.update', { taskId: 't1', value: 33 }), q(2, 'task.update', { taskId: 't1', isDone: false })], { points: [{ id: 'p1', alarmHigh: 32 }] });
    expect(cleared.tasks[0]).toMatchObject({ value: null, isDone: false, level: null });
  });

  it('shows the cause and remedy of a queued completion (0.14.0), and keeps codes a completion leaves out', () => {
    const coded = { ...job, failureCodeId: 'c0', remedyId: 'r0' } as typeof job;
    expect(withQueued(coded, [q(1, 'status.change', { status: 'Completed', failureCodeId: 'c1', remedyId: 'r1' })])).toMatchObject({ status: 'Completed', failureCodeId: 'c1', remedyId: 'r1' });
    expect(withQueued(coded, [q(1, 'status.change', { status: 'Completed' })])).toMatchObject({ failureCodeId: 'c0', remedyId: 'r0' });
  });

  it("leaves out changes that couldn't be sent and other jobs' changes", () => {
    const j = withQueued(job, [q(1, 'status.change', { status: 'Completed' }, { state: 'failed' }), q(2, 'status.change', { status: 'OnHold' }, { workOrderId: 'w2' })]);
    expect(j.status).toBe('Open');
  });
});

describe('stillShown', () => {
  const sent = [
    { ...q(1, 'task.update', { taskId: 't1', isDone: true }), sentAt: 100 },
    { ...q(2, 'photo.add', { kind: 'photo' }, { fileKey: 'f' }), sentAt: 100 },
    { ...q(3, 'comment.add', { body: 'Done' }), sentAt: 300 },
  ];
  it('keeps sent changes on screen until a copy fetched after them arrives', () => {
    expect(stillShown(sent, 200).map((c) => c.clientId)).toEqual(['c3']);
    expect(stillShown(sent, undefined).map((c) => c.clientId)).toEqual(['c1', 'c3']);
  });
  it('does not count a sent photo as still waiting', () => {
    expect(stillShown(sent, undefined).some((c) => c.type === 'photo.add')).toBe(false);
  });
});

describe('serial units on the phone (0.24.0)', () => {
  const spare: StockUnit = { id: 'u1', assetNumber: 'AST-9', serialNumber: 'SN-1', partId: 'p1', storeId: 's1' };
  const onJob = { ...job, asset: { id: 'a1', assetNumber: 'CH-2', name: 'Chiller 2' }, defaultStoreId: 's1', units: [] };
  it('a queued fit moves the unit onto the job', () => {
    const queue = [q(1, 'unit.fit', { unitId: 'u1', assetId: 'a1', serialNumber: 'SN-1', assetNumber: 'AST-9', partId: 'p1', partName: 'Pump' })];
    expect(withQueued(onJob, queue).units).toEqual([{ id: 'u1', assetNumber: 'AST-9', serialNumber: 'SN-1', partId: 'p1', partName: 'Pump', fittedToId: 'a1' }]);
    expect(unitsWithQueued([spare], queue, [onJob])).toEqual([]);
  });
  it('a queued removal to store puts it back in stock', () => {
    const fitted = { ...onJob, units: [{ id: 'u1', assetNumber: 'AST-9', serialNumber: 'SN-1', partId: 'p1', partName: 'Pump', fittedToId: 'a1' }] };
    const toStore = [q(1, 'unit.remove', { unitId: 'u1', outcome: 'Store' })];
    expect(withQueued(fitted, toStore).units).toEqual([]);
    expect(unitsWithQueued([], toStore, [fitted])).toEqual([spare]);
    // To repair or scrap, it doesn't come back to the store.
    expect(unitsWithQueued([], [q(1, 'unit.remove', { unitId: 'u1', outcome: 'Repair' })], [fitted])).toEqual([]);
  });
});

describe('part requests on the phone (0.34.0)', () => {
  const planned = { ...job, defaultStoreId: 's1', plannedLines: [{ id: 'l1', partId: 'p1', storeId: 's1', quantity: 4, issued: 1, requests: [] as never[] }] };
  it('queued request adds to planned and shows Requested', () => {
    const j = withQueued(planned, [q(1, 'part.request', { partId: 'p1', storeId: 's2', quantity: 2, neededBy: '2026-12-10' })]);
    // The job's line wins over the store in the request (the server does the same), and the quantity adds.
    expect(j.plannedLines).toHaveLength(1);
    expect(j.plannedLines![0]).toMatchObject({ id: 'l1', storeId: 's1', quantity: 6, issued: 1 });
    expect(j.plannedLines![0].requests).toEqual([{ id: 'queued-c1', quantity: 2, status: 'Open', state: 'requested', mine: true }]);
    // The copy from the server is not changed.
    expect(planned.plannedLines[0].quantity).toBe(4);
  });
  it('on a line issued beyond its plan, a request adds to what was issued (B14)', () => {
    const over = { ...planned, plannedLines: [{ ...planned.plannedLines[0], quantity: 2, issued: 3 }] };
    const j = withQueued(over, [q(1, 'part.request', { partId: 'p1', quantity: 2 })]);
    expect(j.plannedLines![0].quantity).toBe(5);
    // Taking it back lands on what was issued at the lowest.
    expect(withQueued(j, [q(2, 'part.request.cancel', { requestId: 'queued-c1' })]).plannedLines![0].quantity).toBe(3);
  });
  it('a request for a part the job does not plan makes a line at the chosen store', () => {
    const j = withQueued(planned, [q(1, 'part.request', { partId: 'p9', storeId: 's2', quantity: 3 }), q(2, 'part.request', { partId: 'p9', quantity: 1 })]);
    const line = j.plannedLines!.find((l) => l.partId === 'p9')!;
    expect(j.plannedLines).toHaveLength(2);
    expect(line).toMatchObject({ storeId: 's2', quantity: 4, issued: 0 });
    expect(line.requests!.map((r) => r.quantity)).toEqual([3, 1]);
  });
  it('queued cancel removes the request', () => {
    const asked = { ...job, plannedLines: [{ id: 'l1', partId: 'p1', storeId: 's1', quantity: 6, issued: 1, requests: [
      { id: 'r1', quantity: 2, status: 'Open' as const, state: 'requested' as const, mine: true }, { id: 'r2', quantity: 1, status: 'Open' as const, state: 'requested' as const, mine: false }] }] };
    const j = withQueued(asked, [q(1, 'part.request.cancel', { requestId: 'r1' })]);
    expect(j.plannedLines![0].quantity).toBe(4);
    expect(j.plannedLines![0].requests!.map((r) => r.id)).toEqual(['r2']);
    // Never below what has been issued.
    const used = { ...asked, plannedLines: [{ ...asked.plannedLines[0], quantity: 3, issued: 2 }] };
    expect(withQueued(used, [q(1, 'part.request.cancel', { requestId: 'r1' })]).plannedLines![0].quantity).toBe(2);
    // A request the copy doesn't have changes nothing.
    expect(withQueued(asked, [q(1, 'part.request.cancel', { requestId: 'zz' })]).plannedLines![0].quantity).toBe(6);
  });
  it('a request and its cancel together leave the line as it was', () => {
    const j = withQueued(planned, [q(1, 'part.request', { partId: 'p1', quantity: 2 }), q(2, 'part.request.cancel', { requestId: 'queued-c1' })]);
    expect(j.plannedLines![0].quantity).toBe(4);
    expect(j.plannedLines![0].requests).toEqual([]);
  });
});

describe('locks on the phone (0.40.0)', () => {
  const locked: TechJob = { ...job, isolations: [{ id: 'i1', code: 'MCC-4', where: 'Panel 4' }, { id: 'i2', code: 'V-2', where: 'Valve 2' }] };
  const apply = (seq: number, id: string, lockNumber: string, at: string) => q(seq, 'lockout.apply', { isolationId: id, lockNumber }, { at });

  it('shows a lock on, with its number and the time it was pressed, before it syncs', () => {
    const j = withQueued(locked, [apply(1, 'i1', 'L-7', '2026-11-20T08:00:00Z')]);
    expect(j.isolations![0]).toMatchObject({ lockNumber: 'L-7', appliedAt: '2026-11-20T08:00:00Z' });
    expect(j.isolations![1].appliedAt).toBeUndefined();
    expect(locked.isolations![0].appliedAt).toBeUndefined();
  });

  it('shows the check and the removal after it', () => {
    const j = withQueued(locked, [apply(1, 'i1', 'L-7', '2026-11-20T08:00:00Z'),
      q(2, 'lockout.verify', { isolationId: 'i1' }, { at: '2026-11-20T08:05:00Z' }), q(3, 'lockout.remove', { isolationId: 'i1' }, { at: '2026-11-20T08:50:00Z' })]);
    expect(j.isolations![0]).toMatchObject({ verifiedAt: '2026-11-20T08:05:00Z', removedAt: '2026-11-20T08:50:00Z' });
  });

  it('leaves a check before its lock, and a lock already on, as the server will', () => {
    const j = withQueued(locked, [q(1, 'lockout.verify', { isolationId: 'i1' }, { at: '2026-11-20T08:05:00Z' }), apply(2, 'i2', 'L-1', '2026-11-20T08:00:00Z'),
      apply(3, 'i2', 'L-2', '2026-11-20T08:10:00Z')]);
    expect(j.isolations![0].verifiedAt).toBeUndefined();
    expect(j.isolations![1]).toMatchObject({ lockNumber: 'L-1', appliedAt: '2026-11-20T08:00:00Z' });
  });

  it('starts a new cycle when a removed lock goes on again', () => {
    const done: TechJob = { ...job, isolations: [{ id: 'i1', code: 'MCC-4', where: 'Panel 4', lockNumber: 'L-7', appliedAt: '2026-11-20T07:00:00Z', verifiedAt: '2026-11-20T07:05:00Z',
      removedAt: '2026-11-20T07:50:00Z', signedOffAt: '2026-11-20T07:55:00Z' }] };
    const j = withQueued(done, [apply(1, 'i1', 'L-8', '2026-11-20T08:00:00Z')]);
    expect(j.isolations![0]).toMatchObject({ lockNumber: 'L-8', appliedAt: '2026-11-20T08:00:00Z' });
    expect([j.isolations![0].verifiedAt, j.isolations![0].removedAt, j.isolations![0].signedOffAt]).toEqual([null, null, null]);
  });

  it('stamps removed, unsigned rows with a queued sign-off, and not a lock still on', () => {
    const two: TechJob = { ...job, isolations: [
      { id: 'i1', code: 'A', where: 'a', appliedAt: '2026-11-20T07:00:00Z', verifiedAt: '2026-11-20T07:05:00Z', removedAt: '2026-11-20T07:50:00Z' },
      { id: 'i2', code: 'B', where: 'b', appliedAt: '2026-11-20T07:00:00Z', verifiedAt: '2026-11-20T07:05:00Z' }] };
    const sign = { ...q(1, 'photo.add', signOffChange('w1').payload, { fileKey: 'f' }), at: '2026-11-20T08:00:00Z' };
    const j = withQueued(two, [sign]);
    expect(j.isolations![0].signedOffAt).toBe('2026-11-20T08:00:00Z');
    expect(j.isolations![1].signedOffAt).toBeUndefined();
    expect([j.pendingPhotos, j.pendingSignatures]).toEqual([0, 1]);
  });

  it('keeps a sent sign-off on screen, without counting it as waiting', () => {
    const sentSign = { ...q(1, 'photo.add', signOffChange('w1').payload, { fileKey: 'f' }), sentAt: 100 };
    expect(stillShown([sentSign], undefined)).toHaveLength(1);
    expect(stillShown([sentSign], 200)).toHaveLength(0);
    const one: TechJob = { ...job, isolations: [{ id: 'i1', code: 'A', where: 'a', appliedAt: '2026-11-20T07:00:00Z', removedAt: '2026-11-20T07:50:00Z' }] };
    const j = withQueued(one, [sentSign]);
    expect(j.isolations![0].signedOffAt).toBe('2026-11-20T08:00:00Z');
    expect(j.pendingSignatures).toBe(0);
  });

  it('ignores a lock change that failed', () => {
    const j = withQueued(locked, [{ ...apply(1, 'i1', 'L-7', '2026-11-20T08:00:00Z'), state: 'failed' }]);
    expect(j.isolations![0].appliedAt).toBeUndefined();
  });
});
