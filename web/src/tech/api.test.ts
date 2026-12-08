import { afterEach, describe, expect, it, vi } from 'vitest';
import { setTechUser, fetchBundle, fetchMap, fetchMe, fetchNameplateReadings, fetchPlaces, fetchStock, fillReport, NetworkRefused, Offline, refreshProblem, sendChange, sendPushToken, ServerError, SignedOut, uploadTimeoutMs } from './api';
import type { QueuedChange } from './outbox';
import { clearNetworkRefused, isNetworkRefused } from '@/pages/settings/networks';

const change = (extra: Partial<QueuedChange> = {}): QueuedChange => ({
  clientId: 'c1', userId: 'ann', seq: 1, at: '2026-11-20T08:00:00Z', type: 'comment.add', workOrderId: 'w1', payload: { body: 'Hi' }, state: 'waiting', tries: 0, ...extra,
});

afterEach(() => { vi.unstubAllGlobals(); vi.useRealTimers(); });

describe('api', () => {
  it('gives a big video time to go up on a slow connection', () => {
    expect(uploadTimeoutMs(0)).toBe(60_000);
    expect(uploadTimeoutMs(50 * 1024 * 1024)).toBeGreaterThan(15 * 60_000);
  });

  it('tells a file upload that timed out apart from no signal', async () => {
    vi.useFakeTimers();
    vi.stubGlobal('fetch', (_url: string, init: RequestInit) => new Promise((_, reject) => {
      init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')));
    }));
    const c: QueuedChange = { clientId: 'c1', userId: 'u', seq: 1, at: '2026-11-20T08:00:00Z', type: 'photo.add', workOrderId: 'w1',
      payload: { kind: 'file', fileName: 'v.mp4' }, state: 'waiting', tries: 0, fileKey: 'f' };
    const r = sendChange(c, new Blob(['x']));
    await vi.advanceTimersByTimeAsync(61_000);
    expect(await r).toEqual({ kind: 'retry', timedOut: true });
    vi.stubGlobal('fetch', async () => { throw new TypeError('Failed to fetch'); });
    expect(await sendChange(c, new Blob(['x']))).toEqual({ kind: 'retry' });
    vi.useRealTimers();
  });

  it('gives up on "who is signed in" after a few seconds without an answer (weak signal)', async () => {
    vi.useFakeTimers();
    vi.stubGlobal('fetch', (_url: string, init: RequestInit) => new Promise((_, reject) => {
      init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')));
    }));
    const me = fetchMe();
    const check = expect(me).rejects.toBeInstanceOf(Offline);
    await vi.advanceTimersByTimeAsync(6_000);
    await check;
  });

  it('asks for the jobs only if they changed since the copy on the phone', async () => {
    let sent: string | null = null;
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => {
      sent = new Headers(init.headers).get('If-None-Match');
      return new Response(null, { status: 304 });
    });
    expect(await fetchBundle('"v1"')).toBeNull();
    expect(sent).toBe('"v1"');
  });

  it('returns new jobs with their version', async () => {
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ jobs: [] }), { status: 200, headers: { ETag: '"v2"' } }));
    expect(await fetchBundle('"v1"')).toEqual({ data: { jobs: [] }, etag: '"v2"' });
  });

  it('a queued change says who made it', async () => {
    let body = '';
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => { body = String(init.body); return new Response(JSON.stringify({ status: 'done' }), { status: 200 }); });
    expect(await sendChange(change())).toEqual({ kind: 'done', message: undefined });
    expect(JSON.parse(body).userId).toBe('ann');
  });

  it('a photo says who took it', async () => {
    let form: FormData | undefined;
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => { form = init.body as FormData; return new Response(JSON.stringify({ status: 'done' }), { status: 200 }); });
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'photo', fileName: 'p.jpg' } }), new Blob(['x'], { type: 'image/jpeg' }));
    expect(form?.get('userId')).toBe('ann');
  });

  it('a photo for a step carries the step text, a photo for nothing does not', async () => {
    let form: FormData | undefined;
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => { form = init.body as FormData; return new Response(JSON.stringify({ status: 'done' }), { status: 200 }); });
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'photo', fileName: 'p.jpg', taskId: 't1', stepText: 'Check belt tension' } }), new Blob(['x'], { type: 'image/jpeg' }));
    expect([form?.get('taskId'), form?.get('stepText')]).toEqual(['t1', 'Check belt tension']);
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'photo', fileName: 'p.jpg' } }), new Blob(['x'], { type: 'image/jpeg' }));
    expect(form?.has('stepText')).toBe(false);
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'photo', fileName: 'p.jpg', taskId: 't1', stepText: 'x'.repeat(900) } }), new Blob(['x'], { type: 'image/jpeg' }));
    expect(String(form?.get('stepText')).length).toBe(500);
  });

  it('a lock sign-off is a signature that names its purpose (0.40.0)', async () => {
    let form: FormData | undefined;
    let url = '';
    vi.stubGlobal('fetch', async (u: string, init: RequestInit) => { url = u; form = init.body as FormData; return new Response(JSON.stringify({ status: 'done' }), { status: 200 }); });
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'signature', purpose: 'isolations-removed', fileName: 'locks.png' } }), new Blob(['x'], { type: 'image/png' }));
    expect(url).toBe('/api/tech/files');
    expect([form?.get('kind'), form?.get('purpose'), form?.get('workOrderId')]).toEqual(['signature', 'isolations-removed', 'w1']);
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'signature', fileName: 's.png' } }), new Blob(['x'], { type: 'image/png' }));
    expect(form?.has('purpose')).toBe(false);
  });

  it('a nameplate photo carries its asset and its press (0.32.0)', async () => {
    let form: FormData | undefined;
    let url = '';
    vi.stubGlobal('fetch', async (u: string, init: RequestInit) => { url = u; form = init.body as FormData; return new Response(JSON.stringify({ status: 'done' }), { status: 200 }); });
    await sendChange(change({ type: 'nameplate.photo', workOrderId: undefined, fileKey: 'c1', payload: { kind: 'nameplate', assetId: 'a1', readingClientId: 'p1', fileName: 'nameplate-1.jpg' } }),
      new Blob(['x'], { type: 'image/jpeg' }));
    expect(url).toBe('/api/tech/files');
    expect([form?.get('kind'), form?.get('assetId'), form?.get('readingClientId'), form?.has('workOrderId')]).toEqual(['nameplate', 'a1', 'p1', false]);
    await sendChange(change({ fileKey: 'c1', payload: { kind: 'photo', fileName: 'p.jpg', assetId: 'a1' } }), new Blob(['x'], { type: 'image/jpeg' }));
    expect(form?.has('assetId')).toBe(false);
  });

  it('fetches my nameplate readings: none without the permission, null from an older server', async () => {
    const list = [{ id: 'r1', assetId: 'a1', status: 'Ready' }];
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify(list), { status: 200 }));
    expect(await fetchNameplateReadings()).toEqual(list);
    vi.stubGlobal('fetch', async () => new Response('', { status: 403 }));
    expect(await fetchNameplateReadings()).toEqual([]);
    vi.stubGlobal('fetch', async () => new Response('', { status: 404 }));
    expect(await fetchNameplateReadings()).toBeNull();
  });

  it('a number beyond the range comes back as a refusal with its message, not a retry', async () => {
    const message = 'Enter a number between -99,999,999,999,999 and 99,999,999,999,999.';
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ status: 'rejected', message }), { status: 200 }));
    expect(await sendChange(change({ type: 'task.update', payload: { taskId: 't1', value: 1e15 } }))).toEqual({ kind: 'rejected', message, code: undefined });
  });

  it('a change made by someone else than who is signed in now comes back as otherUser', async () => {
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ status: 'otherUser', code: 'otherUser' }), { status: 409 }));
    expect(await sendChange(change())).toEqual({ kind: 'otherUser' });
  });

  it('a change refused because the subscription is read-only is paused, not failed (0.29.4)', async () => {
    const readOnly = { status: 423, headers: { 'X-Subscription': 'read-only' } };
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'Read-only', status: 423, code: 'subscription-read-only' }), readOnly));
    expect(await sendChange(change())).toEqual({ kind: 'paused' });
    // A photo upload is the same.
    expect(await sendChange(change({ fileKey: 'f1', payload: { kind: 'photo' } }), new Blob(['x']))).toEqual({ kind: 'paused' });
    // A 423 without the header is somebody else's refusal (a locked record, say): shown as the refusal it is.
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'Locked.' }), { status: 423 }));
    expect(await sendChange(change())).toEqual({ kind: 'rejected', message: 'Locked.' });
  });

  it('a change refused while CWorks moves the data from 4CSQL is paused too, and sent after Go live (0.29.7)', async () => {
    const setup = { status: 423, headers: { 'X-Subscription': 'setup' } };
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'Moving', status: 423, code: 'organization-setup' }), setup));
    expect(await sendChange(change())).toEqual({ kind: 'paused' });
  });

  it('a change refused in shadow mode is rejected, not paused (0.45.0)', async () => {
    const shadow = { status: 423, headers: { 'X-Subscription': 'shadow' } };
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'Changes open in CMX on switch day. Keep working in 4CSQL for now.', status: 423, code: 'organization-shadow' }), shadow));
    const r = await sendChange(change());
    expect(r).toEqual({ kind: 'rejected', message: 'Changes open in CMX on switch day. Keep working in 4CSQL for now.' });
    expect(r.kind).not.toBe('paused');
    // A photo upload is the same.
    expect(await sendChange(change({ fileKey: 'f1', payload: { kind: 'photo' } }), new Blob(['x']))).toMatchObject({ kind: 'rejected' });
  });

  it('who is signed in also carries the subscription, for the read-only banner (0.29.4)', async () => {
    const subscription = { state: 'ReadOnly', endsOn: '2027-03-01', readOnlyUntil: '2027-03-15' };
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ user: { id: 'u1', fullName: 'Ann' }, employeeId: 'e1', subscription }), { status: 200 }));
    expect(await fetchMe()).toEqual({ userId: 'u1', employeeId: 'e1', fullName: 'Ann', subscription, mapsOn: false });
  });

  it('maps are on only when the server has a map style and the organization switched them on (0.42.0)', async () => {
    const me = (extra: object) => vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ user: { id: 'u1', fullName: 'Ann' }, employeeId: 'e1', ...extra }), { status: 200 }));
    const style = { styleUrl: 'https://tiles.openfreemap.org/styles/liberty' };
    me({ maps: style, tenant: { settings: { maps: { on: true } } } });
    expect((await fetchMe()).mapsOn).toBe(true);
    me({ maps: null, tenant: { settings: { maps: { on: true } } } });
    expect((await fetchMe()).mapsOn).toBe(false);
    me({ maps: style, tenant: { settings: { maps: { on: false } } } });
    expect((await fetchMe()).mapsOn).toBe(false);
    me({ maps: style, tenant: { settings: {} } });
    expect((await fetchMe()).mapsOn).toBe(false);
    me({}); // an older server
    expect((await fetchMe()).mapsOn).toBe(false);
  });

  it('says the web view\'s version on every call, for the devices list (0.42.0)', async () => {
    const seen: (string | null)[] = [];
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => {
      seen.push(new Headers(init.headers).get('X-App-Version'));
      return new Response('{"status":"done","jobs":[],"user":{"id":"u","fullName":"U"}}', { status: 200 });
    });
    await fetchBundle(); await fetchPlaces(); await fetchStock(); await fetchMap(); await fetchMe(); await sendChange(change());
    expect(__APP_VERSION__).toBeTruthy();
    expect(seen).toEqual(Array(6).fill(__APP_VERSION__));
  });

  it('tells the server how many changes wait on the phone with the jobs only (0.42.0)', async () => {
    const seen: (string | null)[] = [];
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => { seen.push(new Headers(init.headers).get('X-Pending')); return new Response('{"jobs":[]}', { status: 200 }); });
    await fetchBundle('"v1"', false, 3); await fetchBundle(undefined, true, 0); await fetchBundle(); await fetchPlaces(); await fetchMap();
    expect(seen).toEqual(['3', '0', null, null, null]);
  });

  it('asks for the map only if it changed since the copy on the phone (0.42.0)', async () => {
    let url = ''; let sent: string | null = null;
    vi.stubGlobal('fetch', async (u: string, init: RequestInit) => { url = u; sent = new Headers(init.headers).get('If-None-Match'); return new Response(null, { status: 304 }); });
    expect(await fetchMap('"m1"')).toBeNull();
    expect([url, sent]).toEqual(['/api/tech/map', '"m1"']);
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ jobs: [] }), { status: 200, headers: { ETag: '"m2"' } }));
    expect(await fetchMap('"m1"')).toEqual({ data: { jobs: [] }, etag: '"m2"' });
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'Maps are off.' }), { status: 404 }));
    await expect(fetchMap()).rejects.toThrow('Maps are off.');
  });

  it('a server error is told apart from no signal', async () => {
    vi.stubGlobal('fetch', async () => new Response('', { status: 500 }));
    expect(await sendChange(change())).toEqual({ kind: 'retry', serverError: true });
    vi.stubGlobal('fetch', async () => { throw new TypeError('Failed to fetch'); });
    expect(await sendChange(change())).toEqual({ kind: 'retry' });
  });

  it('when the phone knows it has no signal, answers "offline" at once without trying the network', async () => {
    const fetch = vi.fn();
    vi.stubGlobal('fetch', fetch);
    vi.stubGlobal('navigator', { onLine: false });
    await expect(fetchMe()).rejects.toBeInstanceOf(Offline);
    expect(fetch).not.toHaveBeenCalled();
  });
});

describe('refreshProblem', () => {
  it('says why the jobs could not be refreshed, in the server\'s words', () => {
    expect(refreshProblem(new Error("Your account isn't linked to an employee. Ask an administrator to link it under People.")))
      .toBe("Your account isn't linked to an employee. Ask an administrator to link it under People.");
  });
  it('tells a server failure apart from no signal', () => {
    expect(refreshProblem(new ServerError())).toBe('server');
    expect(refreshProblem(new Offline())).toBeNull();
    expect(refreshProblem(new SignedOut(false))).toBeNull();
  });

  it('says the AI didn\'t answer when the server or the CDN gives up, instead of a bare error', async () => {
    const noAnswer = "The AI assistant didn't answer. Try again in a moment.";
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: noAnswer }), { status: 502, headers: { 'Content-Type': 'application/problem+json' } }));
    await expect(fillReport('w1', 'notes')).rejects.toThrow(noAnswer);
    vi.stubGlobal('fetch', async () => new Response('<html>504 Gateway Timeout</html>', { status: 504 }));
    await expect(fillReport('w1', 'notes')).rejects.toThrow(noAnswer);
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'This month\'s AI allowance (2) is used up.' }), { status: 429 }));
    await expect(fillReport('w1', 'notes')).rejects.toThrow('This month\'s AI allowance (2) is used up.');
  });

  it('a 401 with X-Password-Expired says the password expired (0.25.0)', async () => {
    vi.stubGlobal('fetch', async () => new Response('{}', { status: 401, headers: { 'X-Password-Expired': '1' } }));
    const e = await fetchMe().catch((x: unknown) => x);
    expect(e).toBeInstanceOf(SignedOut);
    expect((e as SignedOut).passwordExpired).toBe(true);
    expect((e as SignedOut).revoked).toBe(false);
    const r = await sendChange({ clientId: 'c1', userId: 'u1', seq: 1, at: '2026-11-24T08:00:00Z', type: 'comment.add', payload: {}, state: 'waiting', tries: 0 });
    expect(r).toEqual({ kind: 'signedOut', revoked: false, passwordExpired: true });
    vi.unstubAllGlobals();
  });

  it('a plain 401 is just signed out', async () => {
    vi.stubGlobal('fetch', async () => new Response('{}', { status: 401, headers: { 'X-Session-Revoked': '1' } }));
    const e = (await fetchMe().catch((x: unknown) => x)) as SignedOut;
    expect([e.revoked, e.passwordExpired]).toEqual([true, false]);
    vi.unstubAllGlobals();
  });

  it('a 403 with X-Network-Refused (0.30.0) shows the full-page message and keeps the phone\'s work', async () => {
    vi.stubGlobal('fetch', async () => new Response('{}', { status: 403, headers: { 'X-Network-Refused': '1' } }));
    const e = await fetchMe().catch((x: unknown) => x);
    expect(e).toBeInstanceOf(NetworkRefused);
    expect(e).toBeInstanceOf(Offline); // queued changes wait, as with no signal
    expect(isNetworkRefused()).toBe(true);
    expect(await sendChange(change())).toEqual({ kind: 'retry' });
    clearNetworkRefused();
  });

  it('marks the periodic refresh as background, and the person\'s own refresh as use (R49)', async () => {
    const seen: (string | null)[] = [];
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => { seen.push(new Headers(init.headers).get('X-Background')); return new Response('{"jobs":[],"user":{"id":"u","fullName":"U"}}', { status: 200 }); });
    await fetchBundle('"v1"', true); await fetchPlaces(undefined, true); await fetchStock('"v1"', true); await fetchMe(true); await fetchMap(undefined, true);
    await fetchBundle('"v1"'); await fetchMe(); await fetchMap();
    expect(seen).toEqual(['1', '1', '1', '1', '1', null, null, null]);
  });
});

describe('the technician view names the person it loaded (0.30.2)', () => {
  afterEach(() => { vi.unstubAllGlobals(); setTechUser(undefined); });
  const sent: (string | null)[] = [];
  const answer = (status: number, body: unknown = {}) => {
    sent.length = 0;
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => {
      sent.push(new Headers(init.headers).get('X-Expected-User'));
      return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
    });
  };
  const browser = () => { const assign = vi.fn(); vi.stubGlobal('window', { location: { assign }, dispatchEvent: () => true }); return assign; };

  it('sends the person on the bundle, none on /auth/me, and the change\'s own person on a queued change', async () => {
    browser();
    setTechUser('u1');
    answer(200, { jobs: [] });
    await fetchBundle();
    expect(sent).toEqual(['u1']);
    answer(200, { user: { id: 'u1', fullName: 'A' } });
    await fetchMe();
    expect(sent).toEqual([null]);
    answer(200, { status: 'done' });
    await sendChange(change({ userId: 'u2' }));
    expect(sent).toEqual(['u2']);
  });

  it('sends nothing once the person is forgotten', async () => {
    browser();
    setTechUser('u1');
    setTechUser(undefined);
    answer(200, { jobs: [] });
    await fetchBundle();
    expect(sent).toEqual([null]);
  });

  it('keeps a queued change answered 409 visit-changed (another person is signed in), without reloading', async () => {
    const assign = browser();
    setTechUser('u1');
    answer(409, { code: 'visit-changed' });
    expect(await sendChange(change({ userId: 'u2' }))).toEqual({ kind: 'otherUser' });
    expect(assign).not.toHaveBeenCalled();
  });

  it('reloads the technician view on 409 visit-changed for a fetch, and rejects with Offline', async () => {
    const assign = browser();
    setTechUser('u1');
    answer(409, { code: 'visit-changed' });
    await expect(fetchBundle()).rejects.toBeInstanceOf(Offline);
    expect(assign).toHaveBeenCalledWith('/tech/');
  });

  it('does not reload on 409 visit-changed for the push token, and does not throw', async () => {
    const assign = browser();
    setTechUser('u1');
    answer(409, { code: 'visit-changed' });
    await expect(sendPushToken('tok')).resolves.toBeUndefined();
    expect(assign).not.toHaveBeenCalled();
  });
});
