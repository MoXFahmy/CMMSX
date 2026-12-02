import { afterEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { get } from '@/api/client';
import { setLoadedVisit, supportBanner, supportStrip, visitChanged } from './support';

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

  it('visitChanged is true only when both ids are known and differ', () => {
    expect(visitChanged(null, null)).toBe(false);
    expect(visitChanged('a', null)).toBe(false);
    expect(visitChanged(null, 'b')).toBe(false);
    expect(visitChanged('a', 'a')).toBe(false);
    expect(visitChanged('a', 'b')).toBe(true);
  });
});

describe('the web client and a changed visit (0.30.1, two tabs)', () => {
  afterEach(() => { vi.unstubAllGlobals(); setLoadedVisit(null); });
  const settle = () => new Promise((r) => setTimeout(r, 10));
  const answer = (visit: string | null) => vi.stubGlobal('fetch', async () => new Response('{}', { status: 200, headers: visit ? { 'X-Support-Visit': visit } : {} }));

  it('reloads from the top when an answer names another visit', async () => {
    const assign = vi.fn();
    vi.stubGlobal('window', { location: { assign }, dispatchEvent: () => true });
    setLoadedVisit('v1');
    answer('v2');
    void get('/assets');
    await settle();
    expect(assign).toHaveBeenCalledWith('/');
  });

  it('carries on when the visit is the same, absent, or the call is the console\'s', async () => {
    const assign = vi.fn();
    vi.stubGlobal('window', { location: { assign }, dispatchEvent: () => true });
    setLoadedVisit('v1');
    answer('v1'); await get('/assets');
    answer(null); await get('/assets');
    answer('v9'); void get('/operator/clients'); await settle();
    setLoadedVisit(null);
    answer('v9'); await get('/assets');
    expect(assign).not.toHaveBeenCalled();
  });
});
