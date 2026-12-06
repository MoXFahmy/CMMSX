import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import ar from '@/locales/ar.json';
import { chainageText, chainageVisible, spotBody } from './workSpot';

const en = i18n.getFixedT('en');
const linear = { startChainageKm: 0, endChainageKm: 12.5 };

describe('chainage and the spot on work (0.42.0)', () => {
  it('shows chainage only for a linear asset, and only with maps on', () => {
    expect(chainageVisible(linear, true)).toBe(true);
    expect(chainageVisible(linear, false)).toBe(false);
    expect(chainageVisible({ startChainageKm: null, endChainageKm: null }, true)).toBe(false);
    expect(chainageVisible({ startChainageKm: 0 }, true)).toBe(false);
    expect(chainageVisible(null, true)).toBe(false);
    expect(chainageVisible(undefined, true)).toBe(false);
  });

  it('sends nothing of the spot or chainage with maps off, so a saved one stays', () => {
    expect(spotBody({ spot: { lat: 30.1, lng: 31.2 }, from: 1, to: 2, linear: true }, false)).toEqual({});
  });

  it('sends the four values with managesSpot when maps are on', () => {
    expect(spotBody({ spot: { lat: 30.0444123456, lng: 31.2357 }, from: 7.25, to: '', linear: true }, true)).toEqual({
      managesSpot: true, latitude: 30.044412, longitude: 31.2357, chainageFromKm: 7.25, chainageToKm: null,
    });
    expect(spotBody({ spot: null, from: 3.1, to: 3.4, linear: true }, true)).toEqual({
      managesSpot: true, latitude: null, longitude: null, chainageFromKm: 3.1, chainageToKm: 3.4,
    });
  });

  it('clears the chainage when the asset is not linear, and keeps 3 decimals', () => {
    expect(spotBody({ spot: null, from: 3.1, to: 3.4, linear: false }, true)).toMatchObject({ chainageFromKm: null, chainageToKm: null });
    expect(spotBody({ spot: null, from: 3.1234567, to: '', linear: true }, true)).toMatchObject({ chainageFromKm: 3.123 });
  });

  it('keeps the chainage it holds when the asset could not be loaded, so a failed load never clears it', () => {
    expect(spotBody({ spot: null, from: 3.1, to: 3.4, linear: false, assetUnknown: true }, true)).toMatchObject({ managesSpot: true, chainageFromKm: 3.1, chainageToKm: 3.4 });
    expect(spotBody({ spot: null, from: 3.1, to: 3.4, linear: false, assetUnknown: false }, true)).toMatchObject({ chainageFromKm: null, chainageToKm: null });
  });

  it('writes a point as "At 7.250 km" and a stretch with its length', () => {
    expect(chainageText(7.25, null, en)).toBe('At 7.250 km');
    expect(chainageText(3.1, 3.4, en)).toBe('3.100–3.400 km (300 m)');
    expect(chainageText(null, null, en)).toBeNull();
  });

  it('has the chainage words in Arabic as the word table has them', () => {
    const t = i18n.getFixedT('ar');
    expect(chainageText(7.25, null, t)).toBe('عند 7.250 كم');
    expect(chainageText(3.1, 3.4, t)).toBe('3.100–3.400 كم (300 م)');
    expect(ar.map.markedOnMap).toBe('محدّد على الخريطة');
    expect(ar.map.chainageTip).toBe('المسافة على امتداد الخط من بدايته، بالكيلومتر.');
    expect(ar.map.chainageFrom).toBe('البداية');
    expect(ar.map.chainageTo).toBe('النهاية');
    expect(ar.map.chainageKm).toBe('المسافة على الخط (كم)');
    expect(ar.map.showOnMap).toBe('إظهار على الخريطة');
  });
});
