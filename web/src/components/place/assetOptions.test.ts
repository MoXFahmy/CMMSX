import { describe, expect, it } from 'vitest';
import type { AssetOption } from '../AssetPicker';
import { assetSubLine, flattenAssets, rememberedAsset, siteBoxBehaviour } from './assetOptions';

const a = (id: string, extra: Partial<AssetOption> = {}): AssetOption => ({ id, assetNumber: id, name: id, ...extra });
const val = (assetId: string | null, siteId: string | null = 's1', locationId: string | null = 'l1') => ({ siteId, locationId, assetId });

describe('flattenAssets', () => {
  it('drops an asset repeated across pages and against initial', () => {
    const out = flattenAssets([[a('1'), a('2')], [a('2'), a('3')]], a('3'));
    expect(out.map((o) => o.id)).toEqual(['3', '1', '2']);
  });
});

describe('rememberedAsset', () => {
  it('is null without an asset', () => expect(rememberedAsset(val(null), null, null, new Map())).toBeNull());
  it('uses the picked asset with its own place', () => {
    expect(rememberedAsset(val('1'), a('1', { siteId: 's2', locationId: null }), null, new Map())).toEqual({ id: '1', siteId: 's2', locationId: null });
  });
  it('fills a place-less initial from the value once, then keeps it', () => {
    const cap = new Map();
    expect(rememberedAsset(val('1'), null, a('1'), cap)).toEqual({ id: '1', siteId: 's1', locationId: 'l1' });
    expect(rememberedAsset(val('1', 's1', 'parent'), null, a('1'), cap)).toEqual({ id: '1', siteId: 's1', locationId: 'l1' });
  });
  it('an initial that knows its place beats a captured fallback', () => {
    const cap = new Map();
    // First seen without a place (filter from the URL): captured from the value.
    expect(rememberedAsset(val('1', null, 'up'), null, a('1'), cap)).toEqual({ id: '1', siteId: '', locationId: 'up' });
    // The full asset arrives later: its own place wins, even a place-less one.
    expect(rememberedAsset(val('1', null, 'up'), null, a('1', { siteId: 's1', locationId: null }), cap)).toEqual({ id: '1', siteId: 's1', locationId: null });
  });
  it('a picked asset without a place does not hide an initial that has one', () => {
    expect(rememberedAsset(val('1'), a('1'), a('1', { siteId: 's2', locationId: 'r' }), new Map())).toEqual({ id: '1', siteId: 's2', locationId: 'r' });
  });
  it('synthesises one with an empty site when nothing is known', () => {
    expect(rememberedAsset(val('9', null, null), null, null, new Map())).toEqual({ id: '9', siteId: '', locationId: null });
  });
});

describe('siteBoxBehaviour', () => {
  it('a form site can be changed but not emptied', () => expect(siteBoxBehaviour('form')).toEqual({ clearable: false, allowDeselect: false }));
  it('a filter site can be emptied', () => expect(siteBoxBehaviour('filter')).toEqual({ clearable: true, allowDeselect: true }));
});

describe('assetSubLine', () => {
  const inParent = (n: string) => `in ${n}`;
  const path = 'Main Building › Warehouse';
  const o = (extra: Partial<AssetOption> = {}) => a('1', { locationPath: path, siteName: 'Cairo', ...extra });
  const off = { searching: false, withSite: false };
  it('narrowed to a site shows the path only', () => expect(assetSubLine(o(), off, inParent)).toBe(path));
  it('not narrowed shows the site first', () => expect(assetSubLine(o(), { ...off, withSite: true }, inParent)).toBe(`Cairo › ${path}`));
  it('not narrowed, no location, shows the site', () => expect(assetSubLine(o({ locationPath: null }), { ...off, withSite: true }, inParent)).toBe('Cairo'));
  it('a search hit with a parent, not narrowed', () => expect(assetSubLine(o({ parentNumber: 'AST-00027' }), { searching: true, withSite: true }, inParent)).toBe(`in AST-00027 · Cairo › ${path}`));
  it('a search hit with a parent, narrowed', () => expect(assetSubLine(o({ parentNumber: 'AST-00027' }), { searching: true, withSite: false }, inParent)).toBe(`in AST-00027 · ${path}`));
  it('a parent without a search shows no "in"', () => expect(assetSubLine(o({ parentNumber: 'AST-00027' }), { searching: false, withSite: true }, inParent)).toBe(`Cairo › ${path}`));
  it('no site name falls back to the path', () => expect(assetSubLine(o({ siteName: undefined }), { ...off, withSite: true }, inParent)).toBe(path));
  it('nothing known is null', () => expect(assetSubLine(a('1'), { ...off, withSite: true }, inParent)).toBeNull());
});

describe('rememberedAsset in a filter', () => {
  it('in a filter an asset with no known place is not judged', () => {
    const cap = new Map();
    expect(rememberedAsset(val('A1', 's1', null), null, a('A1'), cap, 'filter')).toBeNull();
    expect(cap.size).toBe(0);
  });
  it('in a filter the asset is judged once its place is known', () => {
    const cap = new Map();
    expect(rememberedAsset(val('A1', 's1', null), null, a('A1'), cap, 'filter')).toBeNull();
    expect(rememberedAsset(val('A1', 's1', null), null, a('A1', { siteId: 'S1', locationId: 'R1' }), cap, 'filter')).toEqual({ id: 'A1', siteId: 'S1', locationId: 'R1' });
  });
});
