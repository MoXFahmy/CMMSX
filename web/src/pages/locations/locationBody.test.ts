import { describe, expect, it } from 'vitest';
import { locationBody, type LocationValues } from './locationBody';

/** 0.42.0 (D5): the location form's body. Only with maps on does it say it manages the position; the loaded pair goes back untouched unless edited. */
const values = (over: Partial<LocationValues> = {}): LocationValues => ({
  siteId: 's1', parentId: null, code: 'B1', name: 'Building', type: 'Building', criticality: 'Medium', description: '', notesToTechnician: '', nameAr: '',
  notesToTechnicianAr: '', latitude: 30.1, longitude: 31.2, isActive: true, costCentreId: null, positionSource: 'Typed', positionAccuracyM: null, ...over,
});

describe('location body', () => {
  it('sends no position flag, source or accuracy with maps off, and keeps the cost-centre flag', () => {
    const body = locationBody(values(), { maps: false, loaded: null, rowVersion: 'rv' });
    expect(body).not.toHaveProperty('managesPosition');
    expect(body).not.toHaveProperty('positionSource');
    expect(body).not.toHaveProperty('positionAccuracyM');
    expect(body).toMatchObject({ latitude: 30.1, longitude: 31.2, managesCostCentre: true, rowVersion: 'rv' });
  });

  it('manages the position with maps on, with its source and accuracy', () => {
    const body = locationBody(values({ positionSource: 'Gps', positionAccuracyM: 12 }), { maps: true, loaded: null });
    expect(body).toMatchObject({ managesPosition: true, positionSource: 'Gps', positionAccuracyM: 12, latitude: 30.1, longitude: 31.2, managesCostCentre: true });
  });

  it('sends an empty position as nulls', () => {
    expect(locationBody(values({ latitude: '', longitude: '' }), { maps: false, loaded: null })).toMatchObject({ latitude: null, longitude: null });
    expect(locationBody(values({ latitude: '', longitude: '', positionSource: 'Gps', positionAccuracyM: 8 }), { maps: true, loaded: null }))
      .toMatchObject({ latitude: null, longitude: null, positionSource: null, positionAccuracyM: null });
  });

  it('sends the loaded pair as loaded when the form shows it rounded to 6 decimals (an unrelated save is not a change), with maps on or off', () => {
    const loaded = { latitude: 30.12345678, longitude: 31.98765432 };
    const form = values({ latitude: 30.123457, longitude: 31.987654, positionSource: 'Import' });
    expect(locationBody(form, { maps: true, loaded })).toMatchObject({ latitude: 30.12345678, longitude: 31.98765432, positionSource: 'Import' });
    expect(locationBody(form, { maps: false, loaded })).toMatchObject({ latitude: 30.12345678, longitude: 31.98765432 });
  });

  it('sends an edited pair as edited', () => {
    const loaded = { latitude: 30.12345678, longitude: 31.98765432 };
    expect(locationBody(values({ latitude: 30.5, longitude: 31.987654 }), { maps: true, loaded })).toMatchObject({ latitude: 30.5, longitude: 31.98765432 });
  });
});
