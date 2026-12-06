import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import '@/i18n';
import i18n from '@/i18n';
import type { Me } from '@/api/types';
import MapPage, { MapLayout } from './MapPage';
import { permitEndsIn } from './mapList';

/**
 * 0.42.0 (§3): the Map page: the layer tabs the person may see, the "not on the map" link, the cap's text, the panel on the reading side,
 * the fallback banner, and a plain "Maps are off" while maps are off (MapLibre never loads then). MapView itself is a stub here.
 */
const state = vi.hoisted(() => ({ perms: [] as string[], mapsOn: true, setUp: true, notOnMap: 3, truncated: false }));

vi.mock('@/map/MapView', async (orig) => ({ ...(await orig<typeof import('@/map/MapView')>()), MapView: () => <div data-map-stub="" /> }));
vi.mock('@/auth/AuthContext', async (orig) => {
  const real = await orig<typeof import('@/auth/AuthContext')>();
  const me = () => ({
    user: { id: 'u1', fullName: 'Mona Adel', email: 'm@example.com', language: 'en' },
    tenant: { id: 't1', name: 'Demo', slug: 'demo', settings: { timeZone: 'Africa/Cairo', maps: { on: state.mapsOn, checkIn: false, checkInRadiusM: 200 } } },
    permissions: state.perms, maps: state.setUp ? { styleUrl: 'https://tiles.openfreemap.org/styles/liberty' } : null,
    access: { limited: false, branches: false, sites: [{ id: 's1', code: 'CAI', name: 'Cairo Plant', isActive: true }] },
  }) as unknown as Me;
  return {
    ...real,
    useAuth: () => ({ me: me(), can: (p: string) => state.perms.includes(p), terms: { site: 'Site', sites: 'Sites', location: 'Location', locations: 'Locations', asset: 'Asset', assets: 'Assets' } }),
    useAuthOptional: () => ({ me: me() }),
  };
});
vi.mock('./mapData', async (orig) => {
  const real = await orig<typeof import('./mapData')>();
  const answer = () => ({ notOnMap: state.notOnMap, truncated: state.truncated });
  return {
    ...real,
    useMapAssets: () => ({ data: { points: [['a1', 'P-01', 30.1, 31.2, 'Active', null]], places: [], lines: [], ...answer() } }),
    useMapWork: () => ({ data: { points: [['w1', 'WO-1', 30.1, 31.2, 'Open', 'High', null, false, false, 3]], rounds: [], ...answer() } }),
    useMapPermits: () => ({ data: { points: [], ...answer() } }),
  };
});

const page = () => withoutStyles(renderHtml(<MapPage />));

describe('map page', () => {
  afterEach(() => { state.perms = []; state.mapsOn = true; state.setUp = true; state.notOnMap = 3; state.truncated = false; });

  it('shows only the Assets tab without workorders.view', () => {
    state.perms = ['assets.view'];
    const html = page();
    expect(html).toContain('data-map-stub');
    expect(html).toMatch(/role="tab"[^>]*>(?:(?!<\/button>)[\s\S])*Assets/);
    expect(html).not.toMatch(/role="tab"[^>]*>(?:(?!<\/button>)[\s\S])*>Work</);
    expect(html).not.toMatch(/role="tab"[^>]*>(?:(?!<\/button>)[\s\S])*Permits/);
    expect(html).toContain('P-01');
  });

  it('shows the Work and Permits tabs with workorders.view', () => {
    state.perms = ['assets.view', 'workorders.view'];
    const html = page();
    expect(html).toMatch(/role="tab"[^>]*>(?:(?!<\/button>)[\s\S])*>Work</);
    expect(html).toMatch(/role="tab"[^>]*>(?:(?!<\/button>)[\s\S])*Permits/);
  });

  it('links "3 not on the map" to the list', () => {
    state.perms = ['assets.view'];
    const html = page();
    expect(html).toMatch(/<a[^>]*href="\/assets"[^>]*>3 not on the map<\/a>/);
  });

  it('says when the answer was cut at the cap', () => {
    state.perms = ['assets.view'];
    expect(page()).not.toContain('Showing the first');
    state.truncated = true;
    expect(page()).toContain('Showing the first 30,000. Choose a site or a filter to see the rest.');
  });

  it('says the cap in Arabic as the word table has it', async () => {
    state.perms = ['assets.view'];
    state.truncated = true;
    await i18n.changeLanguage('ar');
    try {
      expect(page()).toContain('يُعرض أول 30,000. اختر موقعاً أو عامل تصفية لرؤية الباقي.');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('says how long an issued permit has left as "Ends in" (the word table), and nothing once it has ended', async () => {
    const now = new Date('2026-12-06T10:00:00Z');
    const t = i18n.t.bind(i18n);
    expect(permitEndsIn('2026-12-06T11:20:00Z', now, t)).toBe('Ends in 1 h 20 min');
    expect(permitEndsIn('2026-12-06T10:00:00Z', now, t)).toBeNull();
    await i18n.changeLanguage('ar');
    try {
      expect(permitEndsIn('2026-12-06T12:00:00Z', now, i18n.t.bind(i18n))).toBe('ينتهي خلال 2 س');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('puts the panel on the left in English and on the right in Arabic', async () => {
    state.perms = ['assets.view'];
    expect(page()).toContain('data-side="left"');
    await i18n.changeLanguage('ar');
    try {
      const html = page();
      expect(html).toContain('data-side="right"');
      expect(html).toContain('غير ظاهرة على الخريطة');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('shows the fallback banner with Try again over the map', () => {
    const html = renderHtml(<MapLayout side="left" panel={<div />} blank onRetry={() => {}}><div data-map-stub="" /></MapLayout>);
    expect(html).toContain('The map background couldn&#x27;t load. Points and the list still work.');
    expect(html).toContain('Try again');
    expect(renderHtml(<MapLayout side="left" panel={<div />} blank={false} onRetry={() => {}}><div /></MapLayout>)).not.toContain('Try again');
  });

  it('says maps are off, without the map, and links people who can change settings to them', () => {
    state.mapsOn = false;
    state.perms = ['assets.view'];
    let html = page();
    expect(html).toContain('Maps are off.');
    expect(html).not.toContain('data-map-stub');
    expect(html).not.toContain('href="/settings');
    state.perms = ['assets.view', 'settings.manage'];
    html = page();
    expect(html).toContain('href="/settings/organization"');
  });

  // Final review M-i: with no map style on the server the Maps card is hidden, so there is no Settings link to follow.
  it('says maps aren\'t set up on the server, without the Settings link, when the server has no map style', async () => {
    state.setUp = false;
    state.perms = ['assets.view', 'settings.manage'];
    let html = page();
    expect(html).toContain('Maps aren&#x27;t set up on this server.');
    expect(html).not.toContain('Maps are off.');
    expect(html).not.toContain('href="/settings');
    expect(html).not.toContain('data-map-stub');
    await i18n.changeLanguage('ar');
    try {
      html = page();
      expect(html).toContain('الخرائط غير مُعدّة على هذا الخادم.');
      expect(html).not.toContain('href="/settings');
    } finally { await i18n.changeLanguage('en'); }
  });

  // Final review M-j: neither assets.view nor workorders.view: no tabs, so no map (MapLibre never loads), just a plain sentence.
  it('shows a plain sentence and no map when the person can see no layer', async () => {
    state.perms = ['settings.manage'];
    let html = page();
    expect(html).toContain('You don&#x27;t have access to anything on the map.');
    expect(html).not.toContain('data-map-stub');
    expect(html).not.toContain('role="tab"');
    await i18n.changeLanguage('ar');
    try {
      html = page();
      expect(html).toContain('لا تملك صلاحية لعرض أي شيء على الخريطة.');
    } finally { await i18n.changeLanguage('en'); }
  });
});
