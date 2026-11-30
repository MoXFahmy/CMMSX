import { describe, expect, it } from 'vitest';
import { initialSite, isAtOrBelow, placeChange, type PlaceAsset, type PlaceValue } from './placeChange';
import type { HierarchyLocation } from '@/api/types';

const loc = (id: string, siteId: string, parentId: string | null = null): HierarchyLocation =>
  ({ id, siteId, parentId, code: id, name: id, type: 'Room', criticality: 'Medium', isActive: true, assetCount: 0 });

// S1: B1 > F1 > R1, and B2. S2: L2.
const locations = [loc('B1', 'S1'), loc('F1', 'S1', 'B1'), loc('R1', 'S1', 'F1'), loc('B2', 'S1'), loc('L2', 'S2')];
const none: PlaceValue = { siteId: null, locationId: null, assetId: null };
const a = (id: string, siteId: string, locationId: string | null): PlaceAsset => ({ id, siteId, locationId });
const ctx = (over: Partial<Parameters<typeof placeChange>[2]> = {}) => ({ locations, asset: null, mode: 'form' as const, assetScope: 'location' as const, ...over });

describe('place rules (0.29.5)', () => {
  it('a site keeps a location of that site and clears one of another', () => {
    const v = { siteId: 'S1', locationId: 'B1', assetId: null };
    expect(placeChange(v, { kind: 'site', siteId: 'S1' }, ctx())).toEqual({ value: v, cleared: [] });
    expect(placeChange(v, { kind: 'site', siteId: 'S2' }, ctx())).toEqual({ value: { siteId: 'S2', locationId: null, assetId: null }, cleared: ['location'] });
  });

  it('a site change clears an asset of another site, with a note', () => {
    const v = { siteId: 'S1', locationId: null, assetId: 'A1' };
    expect(placeChange(v, { kind: 'site', siteId: 'S2' }, ctx({ asset: a('A1', 'S1', 'R1') })))
      .toEqual({ value: { siteId: 'S2', locationId: null, assetId: null }, cleared: ['asset'] });
  });

  it('clearing the site clears location and asset', () => {
    const v = { siteId: 'S1', locationId: 'B1', assetId: 'A1' };
    expect(placeChange(v, { kind: 'site', siteId: null }, ctx({ asset: a('A1', 'S1', 'R1') })))
      .toEqual({ value: none, cleared: ['location', 'asset'] });
  });

  it('a location fills its site', () => {
    expect(placeChange(none, { kind: 'location', locationId: 'L2' }, ctx()))
      .toEqual({ value: { siteId: 'S2', locationId: 'L2', assetId: null }, cleared: [] });
  });

  it('a location keeps an asset at or below it and clears one elsewhere', () => {
    const v = { siteId: 'S1', locationId: null, assetId: 'A1' };
    expect(placeChange(v, { kind: 'location', locationId: 'B1' }, ctx({ asset: a('A1', 'S1', 'R1') })))
      .toEqual({ value: { siteId: 'S1', locationId: 'B1', assetId: 'A1' }, cleared: [] });
    expect(placeChange(v, { kind: 'location', locationId: 'B1' }, ctx({ asset: a('A1', 'S1', 'B2') })))
      .toEqual({ value: { siteId: 'S1', locationId: 'B1', assetId: null }, cleared: ['asset'] });
  });

  it('the parent scope keeps any asset of the same site when the location changes', () => {
    const v = { siteId: 'S1', locationId: null, assetId: 'A1' };
    expect(placeChange(v, { kind: 'location', locationId: 'B1' }, ctx({ asset: a('A1', 'S1', 'B2'), assetScope: 'site' })))
      .toEqual({ value: { siteId: 'S1', locationId: 'B1', assetId: 'A1' }, cleared: [] });
  });

  it('a form asset fills site and its own location', () => {
    const v = { siteId: 'S1', locationId: 'B1', assetId: null };
    expect(placeChange(v, { kind: 'asset', asset: a('A2', 'S2', 'L2') }, ctx()))
      .toEqual({ value: { siteId: 'S2', locationId: 'L2', assetId: 'A2' }, cleared: [] });
  });

  it('asset with no location empties the location in a form', () => {
    const v = { siteId: 'S1', locationId: 'B1', assetId: null };
    expect(placeChange(v, { kind: 'asset', asset: a('A3', 'S1', null) }, ctx()))
      .toEqual({ value: { siteId: 'S1', locationId: null, assetId: 'A3' }, cleared: [] });
  });

  it("a filter asset keeps a location that holds it and clears one that doesn't", () => {
    const v = { siteId: 'S1', locationId: 'B1', assetId: null };
    const f = ctx({ mode: 'filter' });
    expect(placeChange(v, { kind: 'asset', asset: a('A1', 'S1', 'R1') }, f))
      .toEqual({ value: { siteId: 'S1', locationId: 'B1', assetId: 'A1' }, cleared: [] });
    expect(placeChange(v, { kind: 'asset', asset: a('A4', 'S1', 'B2') }, f))
      .toEqual({ value: { siteId: 'S1', locationId: null, assetId: 'A4' }, cleared: [] });
  });

  it('the parent scope fills an empty location and keeps a chosen one', () => {
    const p = ctx({ assetScope: 'site' });
    expect(placeChange({ siteId: 'S1', locationId: null, assetId: null }, { kind: 'asset', asset: a('A1', 'S1', 'R1') }, p).value)
      .toEqual({ siteId: 'S1', locationId: 'R1', assetId: 'A1' });
    expect(placeChange({ siteId: 'S1', locationId: 'B2', assetId: null }, { kind: 'asset', asset: a('A1', 'S1', 'R1') }, p).value)
      .toEqual({ siteId: 'S1', locationId: 'B2', assetId: 'A1' });
  });

  it('clearing the asset leaves site and location', () => {
    const v = { siteId: 'S1', locationId: 'B1', assetId: 'A1' };
    expect(placeChange(v, { kind: 'asset', asset: null }, ctx({ asset: a('A1', 'S1', 'R1') })))
      .toEqual({ value: { siteId: 'S1', locationId: 'B1', assetId: null }, cleared: [] });
  });

  it('an unknown location is cleared when the site changes', () => {
    const v = { siteId: 'S1', locationId: 'GONE', assetId: null };
    expect(placeChange(v, { kind: 'site', siteId: 'S1' }, ctx()))
      .toEqual({ value: { siteId: 'S1', locationId: null, assetId: null }, cleared: ['location'] });
  });

  it('isAtOrBelow walks up the tree', () => {
    expect(isAtOrBelow(locations, 'R1', 'B1')).toBe(true);
    expect(isAtOrBelow(locations, 'B1', 'B1')).toBe(true);
    expect(isAtOrBelow(locations, 'B2', 'B1')).toBe(false);
    expect(isAtOrBelow(locations, null, 'B1')).toBe(false);
    expect(isAtOrBelow([loc('X', 'S1', 'Y'), loc('Y', 'S1', 'X')], 'X', 'Z')).toBe(false); // a cycle ends
  });

  it('initialSite fills only an empty site and only for one site', () => {
    expect(initialSite([{ id: 'S1' }], none)).toBe('S1');
    expect(initialSite([{ id: 'S1' }], { ...none, siteId: 'S1' })).toBeNull();
    expect(initialSite([{ id: 'S1' }, { id: 'S2' }], none)).toBeNull();
    expect(initialSite([], none)).toBeNull();
  });

  it('a site edit keeps an asset it cannot judge', () => {
    const v: PlaceValue = { siteId: 'S1', locationId: 'B1', assetId: 'A1' };
    expect(placeChange(v, { kind: 'site', siteId: 'S2' }, ctx({ asset: null })))
      .toEqual({ value: { siteId: 'S2', locationId: null, assetId: 'A1' }, cleared: ['location'] });
  });
});
