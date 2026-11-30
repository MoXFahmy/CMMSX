import { describe, expect, it } from 'vitest';
import { reportPlacePatch, reportPlaceValue } from './reportPlace';

describe('report place mapping', () => {
  it('asset-only reports neither read nor write a site', () => {
    expect(reportPlaceValue(false, 's1', 'a1')).toEqual({ siteId: null, locationId: null, assetId: 'a1' });
    expect(reportPlacePatch(false, { siteId: 's2', locationId: null, assetId: 'a2' })).toEqual({ assetId: 'a2' });
  });
  it('reports with a site box keep asset-fills-site', () => {
    expect(reportPlaceValue(true, 's1', 'a1').siteId).toBe('s1');
    expect(reportPlacePatch(true, { siteId: 's2', locationId: null, assetId: 'a2' })).toEqual({ siteId: 's2', assetId: 'a2' });
  });
});
