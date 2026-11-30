import { describe, expect, it } from 'vitest';
import { placeText } from './placeText';

const full = { siteName: 'Hotel', locationPath: 'B1 › R1', assetNumber: 'AC-1', assetName: 'Chiller' };

describe('placeText', () => {
  it('shows asset and location without the site', () => {
    expect(placeText(full, { withSite: false })).toBe('AC-1 · Chiller · B1 › R1');
  });
  it('shows only the location when there is no asset', () => {
    expect(placeText({ ...full, assetNumber: null, assetName: null }, { withSite: false })).toBe('B1 › R1');
  });
  it('falls back to the site for an asset with no location', () => {
    expect(placeText({ ...full, locationPath: null }, { withSite: false })).toBe('AC-1 · Chiller · Hotel');
  });
  it('shows the site alone when that is all there is', () => {
    expect(placeText({ siteName: 'Hotel' }, { withSite: false })).toBe('Hotel');
  });
  it('puts the site in front of the location with withSite', () => {
    expect(placeText(full, { withSite: true })).toBe('AC-1 · Chiller · Hotel › B1 › R1');
    expect(placeText({ ...full, assetNumber: null, assetName: null }, { withSite: true })).toBe('Hotel › B1 › R1');
  });
});
