import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { OPERATOR_SIGNED_OUT, operatorApi } from './api';

let win: EventTarget;
beforeEach(() => { win = new EventTarget(); vi.stubGlobal('window', win); });
afterEach(() => { vi.unstubAllGlobals(); });

const problem = (status: number, title: string) => new Response(JSON.stringify({ title }), { status, headers: { 'Content-Type': 'application/problem+json' } });

describe('operatorApi (0.29.4 console)', () => {
  it('a 401 tells the console it is signed out, and never the client app', async () => {
    vi.stubGlobal('fetch', async () => problem(401, 'Your sign-in timed out. Enter your e-mail and password again.'));
    const heard: string[] = [];
    for (const name of [OPERATOR_SIGNED_OUT, 'cmms:unauthorized']) win.addEventListener(name, () => heard.push(name));
    const e = await operatorApi('/auth/me').catch((x: unknown) => x);
    expect(heard).toEqual(['cmx:operator-signed-out']);
    expect((e as { status: number }).status).toBe(401);
  });

  it('the problem title becomes the message', async () => {
    vi.stubGlobal('fetch', async () => problem(400, 'Choose a password of 12 to 128 characters.'));
    const e = await operatorApi('/auth/setup', { method: 'POST', json: { token: 't', password: 'x' } }).catch((x: unknown) => x);
    expect(e).toMatchObject({ status: 400, message: 'Choose a password of 12 to 128 characters.' });
  });

  it('sends JSON to /api/operator on the same origin', async () => {
    let seen: { url: string; init: RequestInit } | null = null;
    vi.stubGlobal('fetch', async (url: string, init: RequestInit) => { seen = { url, init }; return new Response(JSON.stringify({ next: 'code' }), { status: 200 }); });
    const r = await operatorApi<{ next: string }>('/auth/sign-in', { method: 'POST', json: { email: 'a@b.c', password: 'p' } });
    expect(r.next).toBe('code');
    expect(seen!.url).toBe('/api/operator/auth/sign-in');
    expect(seen!.init.credentials).toBe('same-origin');
    expect(new Headers(seen!.init.headers).get('Content-Type')).toBe('application/json');
    expect(seen!.init.body).toBe(JSON.stringify({ email: 'a@b.c', password: 'p' }));
  });

  it('says there is no connection when nothing answers', async () => {
    vi.stubGlobal('fetch', async () => { throw new TypeError('Failed to fetch'); });
    const e = await operatorApi('/auth/me').catch((x: unknown) => x);
    expect(e).toMatchObject({ status: 0 });
    expect((e as Error).message).not.toMatch(/failed to fetch/i);
  });
});
