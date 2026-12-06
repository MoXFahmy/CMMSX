import { describe, expect, it } from 'vitest';
import { signOffChange } from './safety';
import { backoffMs, drain, FILE_TRIES, retryNow, waitsForPhotos, type OutboxStore, type QueuedChange, type SendResult } from './outbox';

/** An in-memory queue, as IndexedDB would keep it. */
function memoryStore(items: QueuedChange[], files: Record<string, Blob> = {}): OutboxStore & { items: Map<string, QueuedChange>; files: Record<string, Blob> } {
  const map = new Map(items.map((c) => [c.clientId, c]));
  return {
    items: map,
    files,
    list: async (userId) => [...map.values()].filter((c) => c.userId === userId),
    put: async (c) => { map.set(c.clientId, c); },
    remove: async (id) => { map.delete(id); },
    file: async (key) => files[key],
    removeFile: async (key) => { delete files[key]; },
  };
}

const change = (clientId: string, seq: number, userId = 'u1', extra: Partial<QueuedChange> = {}): QueuedChange => ({
  clientId, userId, seq, at: '2026-11-20T08:00:00Z', type: 'comment.add', workOrderId: 'w1', payload: { body: clientId }, state: 'waiting', tries: 0, ...extra,
});

const answers = (map: Record<string, SendResult>) => {
  const sent: string[] = [];
  const send = async (c: QueuedChange) => { sent.push(c.clientId); return map[c.clientId] ?? { kind: 'done' as const }; };
  return { sent, send };
};

describe('drain', () => {
  it('keeps changes waiting while the subscription is paused (read-only)', async () => {
    const store = memoryStore([change('a', 1, 'u1', { tries: 2 }), change('b', 2), change('c', 3)]);
    const { sent, send } = answers({ a: { kind: 'paused' } });
    const r = await drain(store, 'u1', send, () => 1_000);
    // Nothing after the paused change is sent, and the change is kept as it was: waiting, same tries, no wait, not failed.
    expect(sent).toEqual(['a']);
    expect(r).toEqual({ sent: 0, failed: 0, stoppedBy: 'paused' });
    expect(store.items.get('a')).toMatchObject({ state: 'waiting', tries: 2 });
    expect(store.items.get('a')?.nextTryAt).toBeUndefined();
    expect([...store.items.values()].map((c) => c.state)).toEqual(['waiting', 'waiting', 'waiting']);
    // After renewal the next drain sends them all, oldest first.
    const after = answers({});
    const again = await drain(store, 'u1', after.send, () => 2_000);
    expect(after.sent).toEqual(['a', 'b', 'c']);
    expect(again).toEqual({ sent: 3, failed: 0 });
    expect(store.items.size).toBe(0);
  });

  it('sends oldest first and removes what the server took', async () => {
    const store = memoryStore([change('b', 2), change('a', 1), change('c', 3)]);
    const { sent, send } = answers({});
    const r = await drain(store, 'u1', send, () => 0);
    expect(sent).toEqual(['a', 'b', 'c']);
    expect(r).toEqual({ sent: 3, failed: 0 });
    expect(store.items.size).toBe(0);
  });

  it('tells the view which changes the server took', async () => {
    const store = memoryStore([change('a', 1), change('b', 2)]);
    const { send } = answers({ b: { kind: 'rejected', message: 'No', code: undefined } });
    const took: string[] = [];
    await drain(store, 'u1', send, () => 0, undefined, { onSent: (c) => took.push(c.clientId) });
    expect(took).toEqual(['a']);
  });

  it('keeps a rejected change as failed with the reason and goes on to the next', async () => {
    const store = memoryStore([change('a', 1), change('b', 2)]);
    const { sent, send } = answers({ a: { kind: 'rejected', message: 'This work order is cancelled.', code: undefined } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(sent).toEqual(['a', 'b']);
    expect(r).toEqual({ sent: 1, failed: 1 });
    expect(store.items.get('a')).toMatchObject({ state: 'failed', message: 'This work order is cancelled.' });
    // A failed change waits for Retry or Discard: it isn't sent again by the next drain.
    const again = answers({});
    await drain(store, 'u1', again.send, () => 0);
    expect(again.sent).toEqual([]);
  });

  it('stops on retry and backs off 5 s, 10 s, 20 s … up to 5 minutes', async () => {
    expect([0, 1, 2, 3, 10].map(backoffMs)).toEqual([5_000, 10_000, 20_000, 40_000, 300_000]);
    const store = memoryStore([change('a', 1), change('b', 2)]);
    const { sent, send } = answers({ a: { kind: 'retry' } });
    const r = await drain(store, 'u1', send, () => 1_000);
    expect(r.stoppedBy).toBe('retry');
    expect(sent).toEqual(['a']);
    expect(store.items.get('a')).toMatchObject({ state: 'waiting', tries: 1, nextTryAt: 6_000 });
    // Too early: nothing is sent; once the time has come, it is.
    const early = answers({});
    expect((await drain(store, 'u1', early.send, () => 5_999)).stoppedBy).toBe('backoff');
    expect(early.sent).toEqual([]);
    const later = answers({});
    await drain(store, 'u1', later.send, () => 6_000);
    expect(later.sent).toEqual(['a', 'b']);
  });

  it('says it is only waiting (not offline) when the next try is not due, and can skip the wait', async () => {
    const store = memoryStore([change('a', 1, 'u1', { tries: 2, nextTryAt: 60_000 })]);
    const idle = answers({});
    expect((await drain(store, 'u1', idle.send, () => 1_000)).stoppedBy).toBe('backoff');
    expect(idle.sent).toEqual([]);
    const now = answers({});
    expect(await drain(store, 'u1', now.send, () => 1_000, undefined, { ignoreBackoff: true })).toEqual({ sent: 1, failed: 0 });
    expect(now.sent).toEqual(['a']);
  });

  it("never sends another user's changes", async () => {
    const store = memoryStore([change('a1', 1, 'A'), change('b1', 2, 'B'), change('a2', 3, 'A')]);
    const { sent, send } = answers({});
    await drain(store, 'B', send, () => 0);
    expect(sent).toEqual(['b1']);
    expect([...store.items.keys()].sort()).toEqual(['a1', 'a2']);
  });

  it('stops without losing anything when signed out', async () => {
    const store = memoryStore([change('a', 1), change('b', 2)]);
    const { sent, send } = answers({ a: { kind: 'signedOut', revoked: false } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(r.stoppedBy).toBe('signedOut');
    expect(sent).toEqual(['a']);
    expect(store.items.get('a')).toMatchObject({ state: 'waiting', tries: 0 });
    expect(store.items.has('b')).toBe(true);
  });

  it('a 401 keeps the outbox: an expired password stops sending and every change waits (0.25.0)', async () => {
    const store = memoryStore([change('a', 1), change('b', 2), change('c', 3)]);
    const { sent, send } = answers({ a: { kind: 'signedOut', revoked: false, passwordExpired: true } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(r).toMatchObject({ stoppedBy: 'signedOut', failed: 0, sent: 0 });
    expect(sent).toEqual(['a']);
    expect([...store.items.keys()].sort()).toEqual(['a', 'b', 'c']);
    for (const c of store.items.values()) expect(c.state).not.toBe('failed');
  });

  it('sends the photo with its change and forgets it once sent', async () => {
    const photo = new Blob(['jpeg']);
    const store = memoryStore([change('p', 1, 'u1', { type: 'photo.add', fileKey: 'f1' })], { f1: photo });
    let got: Blob | undefined;
    await drain(store, 'u1', async (_c, file) => { got = file; return { kind: 'done' }; }, () => 0);
    expect(got).toBe(photo);
    expect(store.files.f1).toBeUndefined();
  });

  it('reports a note the server sent with a done change', async () => {
    const store = memoryStore([change('a', 1)]);
    const notes: string[] = [];
    await drain(store, 'u1', async () => ({ kind: 'done', message: 'This job was already completed.' }), () => 0, (_c, m) => notes.push(m));
    expect(notes).toEqual(['This job was already completed.']);
  });
});

describe('retryNow', () => {
  it('puts a failed change back in the queue, with force for a conflict', () => {
    const failed = change('a', 1, 'u1', { type: 'task.update', payload: { taskId: 't', reading: '7' }, state: 'failed', message: 'Changed by Olga', code: 'conflict', tries: 3, nextTryAt: 99 });
    const plain = retryNow(failed, false, 'a2');
    expect(plain).toMatchObject({ state: 'waiting', tries: 0, message: undefined, code: undefined, nextTryAt: undefined });
    // The server keeps its answer per id, and nothing was applied: a retry goes out under a new id, keeping its place.
    expect([plain.clientId, plain.seq]).toEqual(['a2', 1]);
    expect((plain.payload as { force?: boolean }).force).toBeUndefined();
    expect((retryNow(failed, true, 'a3').payload as { force?: boolean }).force).toBe(true);
  });
});

describe('drain: who is signed in, and server errors', () => {
  it('stops and keeps the change when someone else is signed in now', async () => {
    const store = memoryStore([change('a', 1), change('b', 2)]);
    const { sent, send } = answers({ a: { kind: 'otherUser' } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(sent).toEqual(['a']);
    expect(r.stoppedBy).toBe('otherUser');
    expect(store.items.get('a')).toMatchObject({ state: 'waiting', tries: 0 });
    expect(store.items.size).toBe(2);
  });

  it('a server error waits and tries again, without counting as no signal', async () => {
    const store = memoryStore([change('a', 1), change('b', 2)]);
    const { sent, send } = answers({ a: { kind: 'retry', serverError: true } });
    const r = await drain(store, 'u1', send, () => 1000);
    expect(sent).toEqual(['a']);
    expect(r.stoppedBy).toBe('serverError');
    expect(store.items.get('a')).toMatchObject({ state: 'waiting', tries: 1, nextTryAt: 1000 + backoffMs(0) });
  });

  it('sets a video aside after it times out 3 times, so the changes behind it go', async () => {
    const video = { type: 'photo.add', payload: { kind: 'file', fileName: 'v.mp4' }, fileKey: 'f', tries: FILE_TRIES - 1 };
    const store = memoryStore([change('a', 1, 'u1', video), change('b', 2)], { f: new Blob(['x']) });
    const { sent, send } = answers({ a: { kind: 'retry', timedOut: true } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(FILE_TRIES).toBe(3);
    expect(sent).toEqual(['a', 'b']);
    expect(r).toEqual({ sent: 1, failed: 1 });
    expect(store.items.get('a')).toMatchObject({ state: 'failed', code: 'tooSlow' });
  });

  it('keeps waiting for a video while there is simply no signal', async () => {
    const store = memoryStore([change('a', 1, 'u1', { type: 'photo.add', payload: { kind: 'file' }, fileKey: 'f', tries: 6 }), change('b', 2)], { f: new Blob(['x']) });
    const { sent, send } = answers({ a: { kind: 'retry' } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(sent).toEqual(['a']);
    expect(r.stoppedBy).toBe('retry');
  });

  it('sets a change aside after the server fails on it 5 times, and sends the rest', async () => {
    const store = memoryStore([change('a', 1, 'u1', { tries: 4 }), change('b', 2)]);
    const { sent, send } = answers({ a: { kind: 'retry', serverError: true } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(sent).toEqual(['a', 'b']);
    expect(r).toEqual({ sent: 1, failed: 1 });
    expect(store.items.get('a')).toMatchObject({ state: 'failed' });
    expect(store.items.get('a')!.message).toMatch(/server/i);
  });
});


describe('drain: a nameplate reading goes after its photos (0.32.0)', () => {
  const photo = (clientId: string, seq: number, press = 'p1') =>
    change(clientId, seq, 'u1', { type: 'nameplate.photo', workOrderId: undefined, payload: { kind: 'nameplate', assetId: 'a1', readingClientId: press }, fileKey: clientId });
  const read = (clientId: string, seq: number, press = 'p1') =>
    change(clientId, seq, 'u1', { type: 'nameplate.read', workOrderId: undefined, payload: { readingClientId: press, assetId: 'a1' } });

  it('holds the read while a photo of the same press is refused, and sends it after the photo once retried', async () => {
    const store = memoryStore([photo('ph1', 1), photo('ph2', 2), read('rd', 3), read('other', 4, 'p2')], { ph1: new Blob(['1']), ph2: new Blob(['2']) });
    const first = answers({ ph2: { kind: 'rejected', message: 'Asset not found.' } });
    const r = await drain(store, 'u1', first.send, () => 0);
    // The read of p1 is held (not sent, still waiting); the next press is not held up.
    expect(first.sent).toEqual(['ph1', 'ph2', 'other']);
    expect(r).toEqual({ sent: 2, failed: 1 });
    expect(store.items.get('rd')).toMatchObject({ state: 'waiting', tries: 0 });
    expect(waitsForPhotos(store.items.get('rd')!, [...store.items.values()])).toBe(true);
    // Still held on the next round: a refused photo stays until Retry or Discard.
    const idle = answers({});
    await drain(store, 'u1', idle.send, () => 0);
    expect(idle.sent).toEqual([]);
    // Retry (a new id, same place): the photo goes first, then the read.
    const failed = store.items.get('ph2')!;
    store.items.delete('ph2');
    store.items.set('ph2b', retryNow(failed, false, 'ph2b'));
    const after = answers({});
    await drain(store, 'u1', after.send, () => 0);
    expect(after.sent).toEqual(['ph2b', 'rd']);
    expect(store.items.size).toBe(0);
  });

  it('never sends the read while a photo is retrying (no signal), and sends it once a refused photo is discarded', async () => {
    const store = memoryStore([photo('ph1', 1), read('rd', 2)], { ph1: new Blob(['1']) });
    const slow = answers({ ph1: { kind: 'retry', timedOut: true } });
    expect((await drain(store, 'u1', slow.send, () => 0)).stoppedBy).toBe('retry');
    expect(slow.sent).toEqual(['ph1']);
    // A photo upload that times out keeps trying (only videos and documents are set aside), so the read can't overtake it.
    store.items.set('ph1', { ...store.items.get('ph1')!, tries: FILE_TRIES + 2, nextTryAt: undefined });
    const again = answers({ ph1: { kind: 'retry', timedOut: true } });
    await drain(store, 'u1', again.send, () => 0);
    expect(again.sent).toEqual(['ph1']);
    // Refused, then discarded: the read goes (the server answers it; with no photo at all it is refused with its reason).
    store.items.delete('ph1');
    const last = answers({ rd: { kind: 'rejected', message: 'A reading takes 1 to 3 photos.' } });
    await drain(store, 'u1', last.send, () => 0);
    expect(last.sent).toEqual(['rd']);
    expect(store.items.get('rd')).toMatchObject({ state: 'failed', message: 'A reading takes 1 to 3 photos.' });
  });

  it('only a nameplate read waits, and only for photos of its own press', () => {
    const queue = [photo('ph1', 1, 'p1'), read('rd2', 2, 'p2'), change('c', 3)];
    expect(waitsForPhotos(queue[1], queue)).toBe(false);
    expect(waitsForPhotos(queue[2], queue)).toBe(false);
    expect(waitsForPhotos(read('rd1', 4, 'p1'), queue)).toBe(true);
  });
});

describe('part requests (0.34.0)', () => {
  it('part.request replays after reconnect, under the same id so the server counts it once', async () => {
    const asked = change('r1', 1, 'u1', { type: 'part.request', payload: { partId: 'p1', storeId: 's1', quantity: 2, neededBy: '2026-12-10' } });
    const store = memoryStore([asked, change('r2', 2, 'u1', { type: 'part.request.cancel', payload: { requestId: 'q9' } })]);
    const offline = answers({ r1: { kind: 'retry' } });
    expect((await drain(store, 'u1', offline.send, () => 0)).stoppedBy).toBe('retry');
    expect(offline.sent).toEqual(['r1']);
    expect(store.items.size).toBe(2);
    const seen: QueuedChange[] = [];
    const online = await drain(store, 'u1', async (c) => { seen.push(c); return { kind: 'done' as const }; }, () => 1_000_000);
    expect(online).toEqual({ sent: 2, failed: 0 });
    expect(seen.map((c) => [c.clientId, c.type])).toEqual([['r1', 'part.request'], ['r2', 'part.request.cancel']]);
    expect(seen[0].payload).toEqual(asked.payload);
    expect(store.items.size).toBe(0);
  });
});

describe('lock sign-off (0.40.0)', () => {
  it('is queued as a signature file with the purpose, and sent with its picture', async () => {
    const c = change('s1', 1, 'u1', { type: 'photo.add', payload: signOffChange('w1').payload, fileKey: 'f1' });
    const store = memoryStore([c], { f1: new Blob(['x']) });
    const seen: { payload: unknown; file?: Blob }[] = [];
    await drain(store, 'u1', async (x, file) => { seen.push({ payload: x.payload, file }); return { kind: 'done' }; }, () => 0);
    expect(seen).toHaveLength(1);
    expect(seen[0].payload).toEqual({ kind: 'signature', purpose: 'isolations-removed' });
    expect(seen[0].file).toBeInstanceOf(Blob);
  });

  it('keeps a lock change refused by the server as failed, with its reason, and goes on', async () => {
    const store = memoryStore([change('a', 1, 'u1', { type: 'lockout.apply', payload: { isolationId: 'i1', lockNumber: 'L-1' } }), change('b', 2, 'u1', { type: 'lockout.verify', payload: { isolationId: 'i2' } })]);
    const { sent, send } = answers({ a: { kind: 'rejected', message: 'Already locked by Sam with lock L-9 at 20 Nov 2026, 07:00.' } });
    const r = await drain(store, 'u1', send, () => 0);
    expect(sent).toEqual(['a', 'b']);
    expect(r).toEqual({ sent: 1, failed: 1 });
    expect(store.items.get('a')).toMatchObject({ state: 'failed', message: expect.stringContaining('Already locked') });
  });
});

describe('tools (0.41.0)', () => {
  const out = change('t1', 1, 'u1', { type: 'tool.checkout', at: '2026-12-06T08:00:00Z', payload: { unitId: 'u1', workOrderId: 'w1' } });
  const back = change('t2', 2, 'u1', { type: 'tool.return', at: '2026-12-06T10:00:00Z', workOrderId: undefined, payload: { unitId: 'u1', hours: 2 } });

  it('queues a checkout and a return with the time they were pressed, and sends them oldest first, once', async () => {
    const store = memoryStore([out, back]);
    const seen: QueuedChange[] = [];
    const r = await drain(store, 'u1', async (c) => { seen.push(c); return { kind: 'done' as const }; }, () => 0);
    expect(r).toEqual({ sent: 2, failed: 0 });
    expect(seen.map((c) => [c.type, c.at])).toEqual([['tool.checkout', '2026-12-06T08:00:00Z'], ['tool.return', '2026-12-06T10:00:00Z']]);
    expect(seen[1].payload).toEqual({ unitId: 'u1', hours: 2 });
    expect(store.items.size).toBe(0);
  });

  it('keeps a checkout the server refused as failed, with its words as given, and goes on', async () => {
    const store = memoryStore([out, back]);
    const refusal = 'Already checked out to Ali at 6 Dec 2026, 07:00.';
    const { sent, send } = answers({ t1: { kind: 'rejected', message: refusal } });
    expect(await drain(store, 'u1', send, () => 0)).toEqual({ sent: 1, failed: 1 });
    expect(sent).toEqual(['t1', 't2']);
    expect(store.items.get('t1')).toMatchObject({ state: 'failed', message: refusal });
  });
});
