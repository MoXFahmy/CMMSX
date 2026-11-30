import { describe, expect, it } from 'vitest';
import type { AssetOption } from '../AssetPicker';
import { flattenAssets, rememberedAsset } from './assetOptions';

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
  it('synthesises one with an empty site when nothing is known', () => {
    expect(rememberedAsset(val('9', null, null), null, null, new Map())).toEqual({ id: '9', siteId: '', locationId: null });
  });
});
