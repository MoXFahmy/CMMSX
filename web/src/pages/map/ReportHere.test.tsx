import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import '@/i18n';
import i18n from '@/i18n';
import { ReportHere } from './ReportHere';

/** 0.42.0 (§5): a report from the map: what is near the tapped spot, then a request or a work order prefilled with it. */
const perms = vi.hoisted(() => ({ list: [] as string[] }));
vi.mock('@/auth/AuthContext', async (orig) => ({ ...(await orig<typeof import('@/auth/AuthContext')>()), useAuth: () => ({ can: (p: string) => perms.list.includes(p), me: null }) }));
vi.mock('./mapData', async (orig) => ({
  ...(await orig<typeof import('./mapData')>()),
  useNear: () => ({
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
  afterEach(() => { perms.list = []; });

  it('suggests the assets nearest first, then the location and the site', () => {
    perms.list = ['requests.create', 'workorders.create'];
    const html = render();
    expect(html).toContain('Pick an asset or location near the spot.');
    const order = ['P-02', 'P-01', 'Packing Hall', 'Cairo Plant'].map((s) => html.indexOf(s));
    expect(order.every((i) => i >= 0)).toBe(true);
    expect([...order].sort((a, b) => a - b)).toEqual(order);
    expect(html).toContain('12 m');
    expect(html).toContain('New request');
    expect(html).toContain('New work order');
  });

  it('asks for the pick in Arabic as the word table has it', async () => {
    await i18n.changeLanguage('ar');
    try {
      expect(render()).toContain('اختر أصلاً أو مكاناً قريباً من النقطة.');
    } finally { await i18n.changeLanguage('en'); }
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
