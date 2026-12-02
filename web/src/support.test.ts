import { afterEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError, apiBlob, get, getBackground, post } from '@/api/client';
import { expectedHeaders, isVisitChanged, loadedOf, setLoaded, supportBanner, supportStrip } from './support';

const support = { visitId: 'v1', clientId: 'c1', clientName: 'Acme Plant', operatorName: 'Sam Operator' };

describe('CWorks support access texts (0.30.1)', () => {
  it('writes the operator strip and the client banner in English', () => {
    expect(supportStrip(support, i18n.t)).toBe("You're in Acme Plant as CWorks support (Sam Operator)");
    expect(supportBanner(['Sam Operator'], i18n.t)).toBe('CWorks support (Sam Operator) is working in your organization.');
    expect(supportBanner(['Sam Operator', 'Lee Two'], i18n.t)).toBe('CWorks support (Sam Operator, Lee Two) is working in your organization.');
  });

  it('shows no banner when nobody from CWorks is in', () => {
    expect(supportBanner([], i18n.t)).toBeNull();
    expect(supportBanner(undefined, i18n.t)).toBeNull();
  });

  it('writes both in Arabic: names unchanged, joined with the Arabic comma, CWorks in Latin letters', async () => {
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try {
      const strip = supportStrip(support, i18n.t);
      expect(strip).toContain('Acme Plant');
      expect(strip).toContain('Sam Operator');
      expect(strip).toContain('CWorks');
      expect(strip).not.toContain("You're");
      const banner = supportBanner(['Sam Operator', 'Lee Two'], i18n.t)!;
      expect(banner).toContain('Sam Operator، Lee Two');
      expect(banner).toContain('CWorks');
      expect(banner).not.toContain('working in');
    } finally { await i18n.changeLanguage(before); }
  });

  it('the expected headers are none before /me answers, "none" without a visit, else the visit id, always with the person', () => {
    setLoaded(undefined);
    expect(expectedHeaders()).toEqual({});
    setLoaded({ userId: 'u1', visitId: null });
    expect(expectedHeaders()).toEqual({ 'X-Expected-Visit': 'none', 'X-Expected-User': 'u1' });
    setLoaded({ userId: 'u1', visitId: 'v1' });
    expect(expectedHeaders()).toEqual({ 'X-Expected-Visit': 'v1', 'X-Expected-User': 'u1' });
    setLoaded(undefined);
  });

  it('reads the loaded person and visit from /me: undefined when /me did not answer', () => {
    expect(loadedOf({ user: { id: 'u1' }, support: support })).toEqual({ userId: 'u1', visitId: 'v1' });
    expect(loadedOf({ user: { id: 'u1' }, support: null })).toEqual({ userId: 'u1', visitId: null });
    expect(loadedOf({ user: { id: 'u1' } })).toEqual({ userId: 'u1', visitId: null });
    expect(loadedOf(null)).toBeUndefined();
    expect(loadedOf(undefined)).toBeUndefined();
  });

  it('only a 409 with the code visit-changed is a changed visit', () => {
    expect(isVisitChanged(409, { code: 'visit-changed' })).toBe(true);
    expect(isVisitChanged(409, { code: 'something-else' })).toBe(false);
    expect(isVisitChanged(409, undefined)).toBe(false);
    expect(isVisitChanged(400, { code: 'visit-changed' })).toBe(false);
  });
});

describe('the web client and a changed visit (0.30.1, two tabs, R22)', () => {
  afterEach(() => { vi.unstubAllGlobals(); setLoaded(undefined); });
  const settle = () => new Promise((r) => setTimeout(r, 10));
  const sentHeaders: (string | null)[] = [];
  const sentUsers: (string | null)[] = [];
  const capture = (status = 200, body = '{}') => {
    sentHeaders.length = 0; sentUsers.length = 0;
    vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => {
      sentHeaders.push(new Headers(init.headers).get('X-Expected-Visit'));
      sentUsers.push(new Headers(init.headers).get('X-Expected-User'));
      return new Response(body, { status, headers: { 'Content-Type': 'application/json' } });
    });
  };
  const browser = () => { const assign = vi.fn(); vi.stubGlobal('window', { location: { assign }, dispatchEvent: () => true }); return assign; };

  it('sends no X-Expected-Visit before /me has answered', async () => {
    browser(); capture();
    await get('/assets');
    expect(sentHeaders).toEqual([null]);
  });

  it('sends "none" once /me said there is no visit, and the visit id once it named one, on every kind of call', async () => {
    browser(); capture();
    setLoaded({ userId: 'u1', visitId: null });
    await get('/assets');
    setLoaded({ userId: 'u1', visitId: 'v1' });
    await get('/assets');
    await getBackground('/alerts');
    await post('/assets', { name: 'Pump' });
    await apiBlob('/reports/export');
    expect(sentHeaders).toEqual(['none', 'v1', 'v1', 'v1', 'v1']);
    expect(sentUsers).toEqual(['u1', 'u1', 'u1', 'u1', 'u1']);
  });

  it("never sends it on the console's paths", async () => {
    browser(); capture();
    setLoaded({ userId: 'u1', visitId: 'v1' });
    await get('/operator/clients');
    setLoaded({ userId: 'u1', visitId: null });
    await get('/operator/me');
    expect(sentHeaders).toEqual([null, null]);
    expect(sentUsers).toEqual([null, null]);
    setLoaded(undefined);
    await get('/assets');
    expect(sentUsers.slice(2)).toEqual([null]);
  });

  it('reloads from the top on a 409 visit-changed, without an error', async () => {
    const assign = browser();
    setLoaded({ userId: 'u1', visitId: 'v1' });
    capture(409, JSON.stringify({ title: 'This tab belongs to another sign-in. It will reload.', status: 409, code: 'visit-changed' }));
    let settled = false;
    void post('/assets', { name: 'Pump' }).then(() => { settled = true; }, () => { settled = true; });
    await settle();
    expect(assign).toHaveBeenCalledWith('/');
    expect(settled).toBe(false); // no error shown: the page is going away
  });

  it('treats any other 409 as an ordinary error', async () => {
    const assign = browser();
    setLoaded({ userId: 'u1', visitId: 'v1' });
    capture(409, JSON.stringify({ title: 'Someone else changed this order.', status: 409, code: 'concurrency' }));
    await expect(post('/assets', { name: 'Pump' })).rejects.toBeInstanceOf(ApiError);
    expect(assign).not.toHaveBeenCalled();
  });

  it('no longer reloads on the X-Support-Visit answer header alone: the reload keys off the 409', async () => {
    const assign = browser();
    setLoaded({ userId: 'u1', visitId: 'v1' });
    vi.stubGlobal('fetch', async () => new Response('{}', { status: 200, headers: { 'X-Support-Visit': 'v2' } }));
    await get('/assets');
    expect(assign).not.toHaveBeenCalled();
  });
});
