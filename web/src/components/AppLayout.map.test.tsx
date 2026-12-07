import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderHtml } from '@/test/render';
import '@/i18n';
import type { Me } from '@/api/types';
import { AppLayout } from './AppLayout';

/** 0.42.0: "Map" in the menu (Operations, after Failure modes) only while maps are on and the person can see assets or work orders. */
const state = vi.hoisted(() => ({ perms: [] as string[], styleUrl: 'https://tiles.openfreemap.org/styles/liberty' as string | null, on: true }));

vi.mock('@/auth/AuthContext', async (orig) => {
  const real = await orig<typeof import('@/auth/AuthContext')>();
  const me = () => ({
    user: { id: 'u1', fullName: 'Mona Adel', email: 'm@example.com', language: 'en' },
    tenant: { id: 't1', name: 'Demo', slug: 'demo', settings: { maps: { on: state.on, checkIn: false, checkInRadiusM: 200 } } },
    permissions: state.perms, maps: state.styleUrl ? { styleUrl: state.styleUrl } : null,
  }) as unknown as Me;
  return {
    ...real,
    useAuth: () => ({ me: me(), can: (p: string) => state.perms.includes(p), terms: { site: 'Site', sites: 'Sites', location: 'Location', locations: 'Locations', asset: 'Asset', assets: 'Assets' } }),
  };
});
// The bar's own pieces have their own tests: here they are stubs, so only the menu is checked.
vi.mock('@/components/AlertBell', () => ({ AlertBell: () => null, useAlerts: () => ({ data: undefined }) }));
vi.mock('@/components/SiteSwitch', () => ({ SiteSwitch: () => null }));
vi.mock('@/components/EmailPreferences', () => ({ EmailPreferences: () => null }));
vi.mock('@/components/SubscriptionBanner', () => ({ SubscriptionBanner: () => null }));
vi.mock('@/components/SupportLine', () => ({ SupportLine: () => null }));
vi.mock('@/components/TwoStepNudge', () => ({ TwoStepNudge: () => null }));
vi.mock('./DevicesModal', () => ({ DevicesModal: () => null }));
vi.mock('@/components/nameplate/NameplateTracker', () => ({ NameplateTracker: () => null }));

const hasMap = () => /href="\/map"/.test(renderHtml(<AppLayout />));

describe('menu: Map', () => {
  afterEach(() => { state.perms = []; state.styleUrl = 'https://tiles.openfreemap.org/styles/liberty'; state.on = true; });

  it('shows with maps on and assets.view or workorders.view', () => {
    state.perms = ['assets.view'];
    expect(hasMap()).toBe(true);
    state.perms = ['workorders.view'];
    expect(hasMap()).toBe(true);
  });

  it('sits after Failure modes', () => {
    state.perms = ['assets.view'];
    const html = renderHtml(<AppLayout />);
    expect(html.indexOf('href="/map"')).toBeGreaterThan(html.indexOf('href="/failure-modes"'));
    expect(html).toContain('aria-label="Map"');
  });

  it('hides without either permission', () => {
    state.perms = ['requests.create'];
    expect(hasMap()).toBe(false);
  });

  it('hides while maps are off: the organization switched them off, or the server has no map style', () => {
    state.perms = ['assets.view', 'workorders.view'];
    state.on = false;
    expect(hasMap()).toBe(false);
    state.on = true;
    state.styleUrl = null;
    expect(hasMap()).toBe(false);
  });
});

describe('header on a narrow phone (layout fix 1, 0.43.0)', () => {
  it('shows the logo and the light/dark button from xs up only, so the account button fits 360 px', () => {
    const html = renderHtml(<AppLayout />);
    expect(html).toMatch(/<img[^>]*mantine-visible-from-xs[^>]*src="\/favicon.svg"|<img[^>]*src="\/favicon.svg"[^>]*mantine-visible-from-xs/);
    expect(html).toMatch(/<button[^>]*mantine-visible-from-xs[^>]*aria-label="Switch between light and dark"|<button[^>]*aria-label="Switch between light and dark"[^>]*mantine-visible-from-xs/);
  });
});
