import { describe, expect, it } from 'vitest';
import { AuthProvider } from '@/auth/AuthContext';
import { renderHtml } from '@/test/render';
import type { PlaceFieldsProps } from './usePlaceFields';
import { PlacePicker } from './PlacePicker';

const empty = { siteId: null, locationId: null, assetId: null };
const html = (p: Partial<PlaceFieldsProps>) => renderHtml(
  <AuthProvider><PlacePicker value={empty} onChange={() => {}} mode="form" assetLabel="Machine" {...p} /></AuthProvider>);

describe('PlacePicker', () => {
  it("form mode shows site, location and asset boxes with the organization's words", () => {
    const h = html({});
    expect(h).toContain('Site');
    expect(h).toContain('Location');
    expect(h).toContain('Machine');
  });
  it('filter mode marks nothing required', () => {
    expect(html({ mode: 'filter' })).not.toContain('required');
  });
  it('form mode marks the site required', () => {
    expect(html({})).toContain('required');
  });
  it('withAsset false shows no asset box', () => {
    expect(html({ withAsset: false })).not.toContain('Machine');
  });
  it('a fixed site hides the site box', () => {
    const h = html({ fixedSiteId: 's1', value: { siteId: 's1', locationId: null, assetId: null } });
    expect(h).not.toContain('>Site<');
    expect(h).toContain('Location');
  });
  it('an error shows instead of a cleared note', () => {
    expect(html({ errors: { assetId: 'Bad' } })).toContain('Bad');
  });
});
