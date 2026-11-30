import { describe, expect, it } from 'vitest';
import { requestPlace } from './requestPlace';

describe('requestPlace', () => {
  it('a scanned asset sends the asset and no location', () => {
    expect(requestPlace({ kind: 'asset', siteId: 's1', assetId: 'a1', locationId: 'l1' })).toEqual({ siteId: 's1', assetId: 'a1', locationId: null });
  });
  it('a scanned location sends the location and no asset', () => {
    expect(requestPlace({ kind: 'location', siteId: 's1', assetId: null, locationId: 'l1' })).toEqual({ siteId: 's1', assetId: null, locationId: 'l1' });
  });
});
