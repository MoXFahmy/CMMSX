import { afterEach, describe, expect, it } from 'vitest';
import { renderSeeded, withoutStyles } from '@/test/render';
import i18n from '@/i18n';
import type { AssetDetail } from '@/api/types';
import { AssetPosition } from './AssetPosition';

/** 0.42.0 (§2, §7): the asset page's position line, Show on map and Along the line. */
const asset = (over: Partial<AssetDetail> = {}) => ({ id: 'a1', assetNumber: 'P-01', ...over }) as AssetDetail;
const view = (a: AssetDetail) => withoutStyles(renderSeeded(<AssetPosition a={a} />, [[['asset', 'a1', 'defects'], { startKm: 0, endKm: 12.5, items: [] }]]));

describe('asset position', () => {
  afterEach(async () => { await i18n.changeLanguage('en'); });

  it('shows how an own position was set, a rough note, and a Show on map link to the map focused on the asset', () => {
    const html = view(asset({ latitude: 30.1, longitude: 31.2, positionSource: 'Gps', positionAccuracyM: 60, positionSetAt: '2026-12-03T10:00:00Z', position: { lat: 30.1, lng: 31.2, src: 3, from: null } }));
    expect(html).toContain('Exact · from the phone, ±60 m, 03 Dec 2026');
    expect(html).toContain('Rough position (±60 m)');
    expect(html).toMatch(/<a[^>]*href="\/map\?assetId=a1"[^>]*>(?:(?!<\/a>)[\s\S])*Show on map/);
  });

  it('says where an inherited position comes from, "approximate"', () => {
    const html = view(asset({ position: { lat: 30.1, lng: 31.2, src: 5, from: 'Packing Hall' } }));
    expect(html).toContain('From Packing Hall (approximate)');
    expect(html).toContain('Show on map');
  });

  it('says it all in Arabic as the word table has it', async () => {
    await i18n.changeLanguage('ar');
    const html = view(asset({ position: { lat: 30.1, lng: 31.2, src: 5, from: 'قاعة التعبئة' } }));
    expect(html).toContain('من قاعة التعبئة (تقريبي)');
    expect(html).toContain('إظهار على الخريطة');
  });

  it('shows the strip only for a linear asset', () => {
    expect(view(asset({ position: { lat: 30.1, lng: 31.2, src: 6, from: 'Cairo Plant' } }))).not.toContain('Along the line');
    expect(view(asset({ startChainageKm: 0, endChainageKm: 12.5, position: { lat: 30.1, lng: 31.2, src: 3, from: null } }))).toContain('Along the line');
  });

  it('shows nothing for an asset with no point at all', () => {
    expect(view(asset())).toBe('');
  });
});
