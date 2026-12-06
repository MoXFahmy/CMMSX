import { describe, expect, it } from 'vitest';
import { assetBody, type AssetBodyValues } from './assetBody';

/** 0.42.0 (D5): the asset form's body. The position and linear parts are managed (and sent) only with maps on; the loaded line goes back unchanged. */
const values = (over: Partial<AssetBodyValues> = {}): AssetBodyValues & { name: string } => ({
  assetNumber: 'A-1', name: 'Pump', commissionedOn: null, disposedOn: null, warrantyExpiresOn: null, purchasePrice: '', currentValue: '', salvageValue: '',
  expectedLifeYears: '', downtimeCostPerHour: '', runsHoursPerDay: 24, endOfLifeOn: null,
  latitude: '', longitude: '', positionSource: null, positionAccuracyM: null, startChainageKm: '', endChainageKm: '', linePoints: null, ...over,
});
const LINE: [number, number][] = [[30, 31], [30, 31.01], [30.01, 31.01]];

describe('asset body', () => {
  it('has no managesPosition, managesLinear or their fields with maps off, and keeps the old flags', () => {
    const body = assetBody(values({ latitude: 30.1, longitude: 31.2, startChainageKm: 0, endChainageKm: 4, linePoints: LINE }), { maps: false, isUnit: false });
    for (const key of ['managesPosition', 'managesLinear', 'latitude', 'longitude', 'positionSource', 'positionAccuracyM', 'startChainageKm', 'endChainageKm', 'linePoints'])
      expect(body).not.toHaveProperty(key);
    expect(body).toMatchObject({ managesCostCentre: true, managesBrand: true, managesRunsHoursPerDay: true, assetNumber: 'A-1' });
  });

  it('manages both parts with maps on', () => {
    const body = assetBody(values({ latitude: 30.1, longitude: 31.2, positionSource: 'Map', startChainageKm: 0, endChainageKm: 4, linePoints: LINE }), { maps: true, isUnit: false });
    expect(body).toMatchObject({
      managesPosition: true, latitude: 30.1, longitude: 31.2, positionSource: 'Map', positionAccuracyM: null,
      managesLinear: true, startChainageKm: 0, endChainageKm: 4, linePoints: LINE,
    });
  });

  it('sends the loaded line back unchanged on a save that did not touch it', () => {
    const body = assetBody(values({ startChainageKm: 0, endChainageKm: 4, linePoints: LINE }), { maps: true, isUnit: false });
    expect(body.linePoints).toBe(LINE);
  });

  it('sends the chainage and the line as nothing when the ends are cleared', () => {
    expect(assetBody(values({ startChainageKm: '', endChainageKm: '', linePoints: LINE }), { maps: true, isUnit: false }))
      .toMatchObject({ managesLinear: true, startChainageKm: null, endChainageKm: null, linePoints: null });
  });

  it('sends the loaded pair as loaded when the form shows it rounded (an unrelated save is not a change)', () => {
    const loaded = { latitude: 30.12345678, longitude: 31.98765432, rowVersion: 'rv' };
    const form = values({ latitude: 30.123457, longitude: 31.987654, positionSource: 'Import' });
    expect(assetBody(form, { maps: true, isUnit: false, loaded })).toMatchObject({ latitude: 30.12345678, longitude: 31.98765432, positionSource: 'Import', rowVersion: 'rv' });
    expect(assetBody(values({ latitude: 30.5, longitude: 31.987654 }), { maps: true, isUnit: false, loaded })).toMatchObject({ latitude: 30.5, longitude: 31.98765432 });
  });

  it('leaves a unit out of both parts (its place is locked)', () => {
    const body = assetBody(values(), { maps: true, isUnit: true });
    expect(body).not.toHaveProperty('managesPosition');
    expect(body).not.toHaveProperty('managesLinear');
    expect(body).toMatchObject({ managesEndOfLife: true });
  });
});
