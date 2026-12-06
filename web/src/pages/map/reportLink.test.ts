import { describe, expect, it } from 'vitest';
import { reportLink } from './reportLink';

/** 0.42.0: "New work order" from a report on the map opens the form with the place and the tapped spot. */
describe('report link', () => {
  it('carries the site, location, asset and the spot rounded to 6 decimals', () => {
    expect(reportLink('workOrder', { siteId: 's1', locationId: 'l1', assetId: 'a1', lat: 30.04441234567, lng: 31.23574567891 }))
      .toBe('/work-orders/new?siteId=s1&locationId=l1&assetId=a1&lat=30.044412&lng=31.235746');
  });

  it('leaves out what is empty', () => {
    expect(reportLink('workOrder', { siteId: 's1', locationId: null, assetId: null, lat: 30.0444, lng: 31.2357 }))
      .toBe('/work-orders/new?siteId=s1&lat=30.0444&lng=31.2357');
    expect(reportLink('workOrder', { siteId: null, lat: -33.8688, lng: 151.2093 })).toBe('/work-orders/new?lat=-33.8688&lng=151.2093');
  });
});
