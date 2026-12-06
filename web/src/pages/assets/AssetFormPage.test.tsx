import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import i18n from '@/i18n';
import type { Me } from '@/api/types';
import { AssetFormPage } from './AssetFormPage';

/** 0.42.0 (§2, §7): the asset form's Position and Linear asset sections are there only when maps are on. (The body is in assetBody.test.ts.) */
const state = vi.hoisted(() => ({ mapsOn: true }));

vi.mock('@/auth/AuthContext', async (orig) => {
  const real = await orig<typeof import('@/auth/AuthContext')>();
  const me = () => ({
    user: { id: 'u1', fullName: 'Mona Adel', email: 'm@example.com', language: 'en' },
    tenant: { id: 't1', name: 'Demo', slug: 'demo', settings: { timeZone: 'Africa/Cairo', currency: 'USD', maps: { on: state.mapsOn, checkIn: false, checkInRadiusM: 200 } } },
    permissions: ['assets.view', 'assets.edit', 'assets.create'], maps: { styleUrl: 'https://tiles.openfreemap.org/styles/liberty' },
    access: { limited: false, branches: false, sites: [] },
  }) as unknown as Me;
  return {
    ...real,
    useAuth: () => ({ me: me(), can: () => true, terms: { site: 'Site', sites: 'Sites', location: 'Location', locations: 'Locations', asset: 'Asset', assets: 'Assets' } }),
    useAuthOptional: () => ({ me: me() }),
  };
});

const form = () => withoutStyles(renderHtml(<AssetFormPage />));

describe('asset form', () => {
  afterEach(async () => { state.mapsOn = true; await i18n.changeLanguage('en'); });

  it('has no Position and no Linear asset section with maps off', () => {
    state.mapsOn = false;
    const html = form();
    expect(html).toContain('General');
    expect(html).not.toContain('>Position<');
    expect(html).not.toContain('>Linear asset<');
    expect(html).not.toContain('Pick on map');
  });

  it('has both sections with maps on, with their actions', () => {
    const html = form();
    expect(html).toContain('>Position<');
    expect(html).toContain('>Linear asset<');
    expect(html).toContain('Pick on map');
    expect(html).toContain('Use my position');
    expect(html).toContain('Start (km)');
    expect(html).toContain('End (km)');
  });

  it('keeps Draw the line until both ends are set, and gives Chainage its tooltip text', () => {
    const html = form();
    expect(html).toMatch(/<button[^>]*disabled[^>]*>(?:(?!<\/button>)[\s\S])*Draw the line/);
    expect(html).toContain('Distance along the line from its start, in kilometres.');
  });

  it('says the sections in Arabic as the word table has them', async () => {
    await i18n.changeLanguage('ar');
    const html = form();
    expect(html).toContain('>الموقع على الخريطة<');
    expect(html).toContain('>أصل خطي<');
    expect(html).toContain('اختر على الخريطة');
    expect(html).toContain('استخدم موقعي');
    expect(html).toContain('ارسم الخط');
    expect(html).toContain('المسافة على امتداد الخط من بدايته، بالكيلومتر.');
  });
});
