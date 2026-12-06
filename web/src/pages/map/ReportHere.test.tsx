import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import '@/i18n';
import i18n from '@/i18n';
import { distanceText, ReportHere } from './ReportHere';

/** 0.42.0 (§5): a report from the map: what is near the tapped spot, then a request or a work order prefilled with it. */
const perms = vi.hoisted(() => ({ list: [] as string[], nearFailed: false }));
vi.mock('@/auth/AuthContext', async (orig) => ({ ...(await orig<typeof import('@/auth/AuthContext')>()), useAuth: () => ({ can: (p: string) => perms.list.includes(p), me: null }) }));
vi.mock('./mapData', async (orig) => ({
  ...(await orig<typeof import('./mapData')>()),
  useNear: () => (perms.nearFailed ? { data: undefined, isLoading: false, isError: true } : {
    isError: false,
    data: {
      assets: [{ id: 'a2', number: 'P-02', name: 'Feed pump', distanceM: 12 }, { id: 'a1', number: 'P-01', name: 'Main pump', distanceM: 64 }],
      location: { id: 'l1', name: 'Packing Hall', distanceM: 140 },
      site: { id: 's1', name: 'Cairo Plant' },
    },
    isLoading: false,
  }),
}));

const point = { lat: 30.0444, lng: 31.2357 };
const render = () => withoutStyles(renderHtml(<ReportHere point={point} onRequest={() => {}} onClose={() => {}} />));

describe('report a problem here', () => {
  afterEach(() => { perms.list = []; perms.nearFailed = false; });

  it('suggests the assets nearest first, then the location and the site', () => {
    perms.list = ['requests.create', 'workorders.create'];
    const html = render();
    expect(html).toContain('Pick an asset or location near the spot.');
    const order = ['P-02', 'P-01', 'Packing Hall', 'Cairo Plant'].map((s) => html.indexOf(s));
    expect(order.every((i) => i >= 0)).toBe(true);
    expect([...order].sort((a, b) => a - b)).toEqual(order);
    expect(html).toContain('10 m'); // 12 m, rounded to 10 as everywhere on the map (final review M-k)
    expect(html).toContain('New request');
    expect(html).toContain('New work order');
  });

  it('asks for the pick in Arabic as the word table has it', async () => {
    await i18n.changeLanguage('ar');
    try {
      expect(render()).toContain('اختر أصلاً أو مكاناً قريباً من النقطة.');
    } finally { await i18n.changeLanguage('en'); }
  });

  // Final review M-k: a failed /map/near is an error, not "Nothing on record near this spot".
  it('says the lookup failed, not that nothing is near, when /map/near fails', async () => {
    perms.list = ['requests.create', 'workorders.create'];
    perms.nearFailed = true;
    let html = render();
    expect(html).toContain('Couldn&#x27;t look up what&#x27;s near this spot. Pick the place on the form.');
    expect(html).toContain('role="alert"');
    expect(html).not.toContain('Nothing on record near this spot.');
    expect(html).toContain('New request');
    await i18n.changeLanguage('ar');
    try {
      html = render();
      expect(html).toContain('تعذّر البحث عمّا هو قريب من هذا الموضع. اختر المكان في النموذج.');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('rounds distances as the map does everywhere: metres to 10 under 1 km, else km with one decimal', () => {
    const t = i18n.getFixedT('en');
    expect(distanceText(12, t)).toBe('10 m');
    expect(distanceText(64, t)).toBe('60 m');
    expect(distanceText(994, t)).toBe('990 m');
    expect(distanceText(996, t)).toBe('1 km');
    expect(distanceText(1234, t)).toBe('1.2 km');
  });

  it('offers New request only with requests.create', () => {
    perms.list = ['workorders.create'];
    const html = render();
    expect(html).not.toContain('New request');
    expect(html).toContain('New work order');
  });

  it('offers New work order only with workorders.create', () => {
    perms.list = ['requests.create'];
    const html = render();
    expect(html).toContain('New request');
    expect(html).not.toContain('New work order');
  });
});
