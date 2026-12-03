import { describe, expect, it } from 'vitest';
import type { NameplateReadingView, NameplateStatus } from '@/api/types';
import type { QueuedChange } from './outbox';
import type { SentChange } from './overlay';
import { NetworkRefused, Offline, ServerError, SignedOut, TimedOut } from './api';
import { findReading, newlyReady, nextSeen, phoneReadings, queueDiscard, queueReading, queueRetry, queueSave, refusedFor, syncFailure, syncReadings, toCheck, type NewChange } from './nameplate';

const capture = () => {
  const calls: NewChange[][] = [];
  return { calls, queue: async (items: NewChange[]) => { calls.push(items); } };
};

const reading = (id: string, status: NameplateStatus, extra: Partial<NameplateReadingView> = {}): NameplateReadingView => ({
  id, assetId: 'a1', status, photoIds: [], proposal: null, failure: null, canDiscard: true, createdAt: '2026-12-03T08:00:00Z', requestedByName: 'Tina', clientId: null, ...extra,
});

const proposal = { rows: [], alsoOnPlate: '' };

const change = (clientId: string, seq: number, type: string, payload: unknown, extra: Partial<QueuedChange> = {}): QueuedChange => ({
  clientId, userId: 'u1', seq, at: '2026-12-03T09:00:00Z', type, payload, state: 'waiting', tries: 0, ...extra,
});

const sentOf = (c: QueuedChange, sentAt = 1): SentChange => ({ ...c, sentAt });

describe('queueing a press', () => {
  it('queueReading puts photos before the read change, all with one readingClientId', async () => {
    const { calls, queue } = capture();
    const a = new Blob(['a']); const b = new Blob(['b']);
    const id = await queueReading('a1', [a, b], queue, () => 'press-1');
    expect(id).toBe('press-1');
    // One call, so the photos and the read are numbered together, photos first.
    expect(calls).toHaveLength(1);
    const items = calls[0];
    expect(items.map((x) => x.type)).toEqual(['nameplate.photo', 'nameplate.photo', 'nameplate.read']);
    expect(items.map((x) => (x.payload as { readingClientId: string }).readingClientId)).toEqual(['press-1', 'press-1', 'press-1']);
    expect(items.map((x) => (x.payload as { assetId: string }).assetId)).toEqual(['a1', 'a1', 'a1']);
    expect(items[0].payload).toMatchObject({ kind: 'nameplate' });
    expect(items.map((x) => x.file?.blob)).toEqual([a, b, undefined]);
    expect(items[0].file?.fileName).toMatch(/\.jpg$/);
    expect(items.every((x) => x.workOrderId === undefined)).toBe(true);
  });

  it('more than 3 photos is refused before queueing', async () => {
    const { calls, queue } = capture();
    const four = [1, 2, 3, 4].map((n) => new Blob([String(n)]));
    await expect(queueReading('a1', four, queue)).rejects.toThrow();
    await expect(queueReading('a1', [], queue)).rejects.toThrow();
    expect(calls).toEqual([]);
    await queueReading('a1', four.slice(0, 3), queue);
    expect(calls[0].filter((x) => x.type === 'nameplate.photo')).toHaveLength(3);
  });

  it('queueSave queues a nameplate.save with the body', async () => {
    const { calls, queue } = capture();
    const body = { values: [{ field: 'power_kw', value: '15', matchedId: null }], alsoOnPlate: 'IP55' };
    await queueSave(reading('r1', 'Ready'), body, queue);
    expect(calls).toEqual([[{ type: 'nameplate.save', payload: { readingId: 'r1', assetId: 'a1', values: body.values, alsoOnPlate: 'IP55' } }]]);
  });

  it('queues a retry or a discard of a failed reading by its id', async () => {
    const { calls, queue } = capture();
    await queueRetry(reading('r1', 'Failed'), queue);
    await queueDiscard(reading('r1', 'Failed'), queue);
    expect(calls).toEqual([
      [{ type: 'nameplate.retry', payload: { readingId: 'r1', assetId: 'a1' } }],
      [{ type: 'nameplate.discard', payload: { readingId: 'r1', assetId: 'a1' } }],
    ]);
  });
});

describe('notices', () => {
  it('newlyReady notices each reading once', () => {
    const list = [reading('r1', 'Ready', { proposal }), reading('r2', 'Failed'), reading('r3', 'Queued')];
    expect(newlyReady(list, new Set()).map((r) => r.id)).toEqual(['r1', 'r2']);
    const seen = new Set(nextSeen(list));
    expect(newlyReady(list, seen)).toEqual([]);
    // r3 is read later: only r3 is new.
    const later = [reading('r1', 'Ready', { proposal }), reading('r2', 'Failed'), reading('r3', 'Ready', { proposal })];
    expect(newlyReady(later, seen).map((r) => r.id)).toEqual(['r3']);
    // A failed reading tried again and now ready is told again.
    const seen2 = new Set(nextSeen(later));
    expect(newlyReady([reading('r2', 'Queued')], seen2)).toEqual([]);
    const seen3 = new Set(nextSeen([reading('r2', 'Queued')]));
    expect(newlyReady([reading('r2', 'Ready', { proposal })], seen3).map((r) => r.id)).toEqual(['r2']);
  });

  it('keeps the list and the seen readings on the phone, so a notice is not repeated after a restart', async () => {
    const meta = new Map<string, unknown>();
    const deps = (list: NameplateReadingView[] | null) => ({
      fetch: async () => list,
      getMeta: async <T,>(k: string) => meta.get(k) as T | undefined,
      setMeta: async (k: string, v: unknown) => { meta.set(k, v); },
    });
    const list = [reading('r1', 'Ready', { proposal }), reading('r2', 'Reading')];
    const first = await syncReadings('u1', deps(list));
    expect(first?.notice.map((r) => r.id)).toEqual(['r1']);
    expect(meta.get('nameplate:u1')).toEqual(list);
    // The phone restarts: the memory is the meta store.
    const again = await syncReadings('u1', deps(list));
    expect(again?.notice).toEqual([]);
    // Another person on the same phone is told about their own.
    expect((await syncReadings('u2', deps(list)))?.notice.map((r) => r.id)).toEqual(['r1']);
    // An older server without the list: nothing changes.
    expect(await syncReadings('u1', deps(null))).toBeNull();
    expect(meta.get('nameplate:u1')).toEqual(list);
  });
});

describe('a failed sync', () => {
  it('never marks the phone offline: only an ended sign-in is acted on, anything else is tried again on the next poll', () => {
    // A poll runs every few seconds while a reading is being read: one slow or lost answer must not show "Offline" across the app
    // or stop the poll that brings the notice. Whether the phone is online is decided by the refresh's own calls.
    expect(syncFailure(new SignedOut(false))).toBe('signedOut');
    expect(syncFailure(new SignedOut(true))).toBe('signedOut');
    for (const e of [new Offline(), new TimedOut(), new ServerError(), new NetworkRefused(), new Error('Request failed (400)'), 'odd']) {
      expect(syncFailure(e)).toBe('tryAgain');
    }
  });
});

describe('what the phone shows', () => {
  const press = (id: string, seq: number, extra: Partial<QueuedChange> = {}) => change(`read-${id}`, seq, 'nameplate.read', { readingClientId: id, assetId: 'a1' }, extra);
  const photo = (id: string, seq: number, extra: Partial<QueuedChange> = {}) =>
    change(`photo-${id}-${seq}`, seq, 'nameplate.photo', { kind: 'nameplate', readingClientId: id, assetId: 'a1', fileName: 'nameplate-1.jpg' }, { fileKey: `photo-${id}-${seq}`, ...extra });

  it('a press the server does not list yet waits on the phone; once listed, the server says', () => {
    const queue = [photo('p1', 1), press('p1', 2)];
    const [waiting] = phoneReadings([], queue, []);
    expect(waiting).toMatchObject({ key: 'p1', clientId: 'p1', assetId: 'a1', state: 'waiting' });
    // Sent, not listed yet: being read.
    expect(phoneReadings([], [], [sentOf(press('p1', 2))])[0]).toMatchObject({ key: 'p1', state: 'working' });
    // Listed under the phone's id: the server's state wins, under the server's id.
    const listed = phoneReadings([reading('r1', 'Ready', { clientId: 'p1', proposal })], [], [sentOf(press('p1', 2))]);
    expect(listed).toHaveLength(1);
    expect(listed[0]).toMatchObject({ key: 'r1', clientId: 'p1', state: 'ready' });
    expect(phoneReadings([reading('r1', 'Reading', { clientId: 'p1' })], [], [])[0].state).toBe('working');
    expect(phoneReadings([reading('r1', 'Failed', { clientId: 'p1', failure: 'No answer' })], [], [])[0].state).toBe('failed');
    // Ready without a proposal is not reviewed.
    expect(phoneReadings([reading('r1', 'Ready')], [], [])[0].state).toBe('empty');
  });

  it('a refused press shows the reason: its own, or a refused photo that holds it', () => {
    const refused = phoneReadings([], [press('p1', 2, { state: 'failed', message: 'A reading takes 1 to 3 photos.' })], []);
    expect(refused[0]).toMatchObject({ state: 'refused', message: 'A reading takes 1 to 3 photos.' });
    const held = phoneReadings([], [photo('p1', 1, { state: 'failed', message: 'Asset not found.' }), press('p1', 2)], []);
    expect(held[0]).toMatchObject({ state: 'refused', message: 'Asset not found.' });
  });

  it('a waiting save, discard or retry shows as such; a refused save shows its message on the reading', () => {
    const ready = reading('r1', 'Ready', { proposal });
    const save = change('s1', 5, 'nameplate.save', { readingId: 'r1', assetId: 'a1', values: [], alsoOnPlate: null });
    expect(phoneReadings([ready], [save], [])[0].state).toBe('saving');
    expect(phoneReadings([ready], [], [sentOf(save)])[0].state).toBe('saving');
    const refusedSave = { ...save, state: 'failed' as const, message: 'Power must be a number.' };
    expect(phoneReadings([ready], [refusedSave], [])[0]).toMatchObject({ state: 'ready', message: 'Power must be a number.' });
    const discard = change('d1', 6, 'nameplate.discard', { readingId: 'r1', assetId: 'a1' });
    expect(phoneReadings([ready], [discard], [])[0].state).toBe('discarding');
    const failed = reading('r2', 'Failed');
    const retry = change('t1', 7, 'nameplate.retry', { readingId: 'r2', assetId: 'a1' });
    expect(phoneReadings([failed], [retry], [])[0].state).toBe('waiting');
    expect(phoneReadings([failed], [], [sentOf(retry)])[0].state).toBe('working');
  });

  it('lists ready and failed readings to check, newest first, and finds one by either id', () => {
    const list = phoneReadings([
      reading('r1', 'Ready', { proposal, createdAt: '2026-12-01T08:00:00Z' }),
      reading('r2', 'Failed', { createdAt: '2026-12-02T08:00:00Z' }),
      reading('r3', 'Queued'),
      reading('r4', 'Ready', { proposal, clientId: 'p4' }),
    ], [change('d4', 9, 'nameplate.discard', { readingId: 'r4', assetId: 'a1' })], []);
    expect(toCheck(list).map((r) => r.key)).toEqual(['r2', 'r1']);
    expect(findReading(list, 'p4')?.key).toBe('r4');
    expect(findReading(list, 'r3')?.state).toBe('working');
    expect(findReading(list, 'nope')).toBeUndefined();
  });

  it('finds the refused answers to a reading, to replace them with a new one', () => {
    const save = change('s1', 5, 'nameplate.save', { readingId: 'r1', assetId: 'a1' }, { state: 'failed', message: 'No' });
    const waiting = change('s2', 6, 'nameplate.save', { readingId: 'r1', assetId: 'a1' });
    const other = change('s3', 7, 'nameplate.retry', { readingId: 'r2', assetId: 'a1' }, { state: 'failed', message: 'No' });
    const comment = change('c1', 8, 'comment.add', { readingId: 'r1' }, { state: 'failed', message: 'No' });
    expect(refusedFor([save, waiting, other, comment], 'r1').map((c) => c.clientId)).toEqual(['s1']);
  });
});
