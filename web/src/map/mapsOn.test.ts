import { describe, expect, it } from 'vitest';
import type { Me } from '@/api/types';
import { mapsOn } from './mapsOn';

/** 0.42.0 (D4): maps are on when the server has a style and the organization's switch is on. */
const me = (maps: Me['maps'], on?: boolean) => ({ maps, tenant: { settings: on === undefined ? {} : { maps: { on, checkIn: false, checkInRadiusM: 200 } } } }) as unknown as Me;

describe('mapsOn', () => {
  it('is off without a server style, whatever the switch', () => {
    expect(mapsOn(me(null, true))).toBe(false);
    expect(mapsOn(me({ styleUrl: '' }, true))).toBe(false);
  });
  it('is off with a style while the organization has maps off or no maps settings', () => {
    expect(mapsOn(me({ styleUrl: 'https://tiles.openfreemap.org/styles/liberty' }, false))).toBe(false);
    expect(mapsOn(me({ styleUrl: 'https://tiles.openfreemap.org/styles/liberty' }))).toBe(false);
  });
  it('is on with both', () => {
    expect(mapsOn(me({ styleUrl: 'https://tiles.openfreemap.org/styles/liberty' }, true))).toBe(true);
  });
  it('is off before sign-in', () => {
    expect(mapsOn(null)).toBe(false);
    expect(mapsOn(undefined)).toBe(false);
  });
});
