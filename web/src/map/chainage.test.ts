import { describe, expect, it } from 'vitest';
import { formatKm, fraction, isLinear, lineBetween, placeOnLine, segment, workPlace } from './chainage';
import type { LatLng } from './geo';

/** 0.42.0: the shared line L3 on chainage 0–4 km (the server's ChainageTests use the same numbers, 1e-6 degrees). */
const L3 = [[30.0, 31.0], [30.0, 31.01], [30.01, 31.01]];
const near = (p: LatLng | null, lat: number, lng: number) => {
  expect(p).not.toBeNull();
  expect(Math.abs(p!.lat - lat), `lat ${p!.lat}`).toBeLessThanOrEqual(1e-6);
  expect(Math.abs(p!.lng - lng), `lng ${p!.lng}`).toBeLessThanOrEqual(1e-6);
};

describe('chainage', () => {
  it('places a chainage along a three-point line', () => {
    near(placeOnLine(L3, 0, 4, 0), 30.0, 31.0);
    near(placeOnLine(L3, 0, 4, 1), 30.0, 31.0053868);
    near(placeOnLine(L3, 0, 4, 2), 30.0006699, 31.01);
    near(placeOnLine(L3, 0, 4, 4), 30.01, 31.01);
  });

  it('puts a segment at its middle chainage, a point at its chainage', () => {
    near(workPlace(L3, 0, 4, 1, 3), 30.0006699, 31.01);
    expect(workPlace(L3, 0, 4, 1)).toEqual(placeOnLine(L3, 0, 4, 1));
    expect(workPlace(L3, 0, 4, 1, null)).toEqual(placeOnLine(L3, 0, 4, 1));
  });

  it('clamps outside the range and needs a line and a range', () => {
    near(placeOnLine(L3, 0, 4, 9), 30.01, 31.01);
    near(placeOnLine(L3, 0, 4, -3), 30.0, 31.0);
    expect(placeOnLine([[30.0, 31.0]], 0, 4, 1)).toBeNull();
    expect(placeOnLine(L3, 4, 4, 4)).toBeNull();
  });

  it('gives the share of the way (the card: 7.250 km on 0.000–12.500 km is 58 %)', () => {
    expect(fraction(0, 12.5, 7.25)).toBe(0.58);
    expect(fraction(0, 12.5, 20)).toBe(1);
    expect(fraction(0, 12.5, -1)).toBe(0);
    expect(fraction(5, 5, 5)).toBe(0);
  });

  it('writes chainage with 3 decimals and a segment with its length in metres', () => {
    expect(formatKm(12.35)).toBe('12.350');
    expect(formatKm(7.25)).toBe('7.250');
    expect(formatKm(0)).toBe('0.000');
    expect(segment(3.1, 3.4)).toEqual({ from: '3.100', to: '3.400', metres: 300 });
  });

  it('calls an asset linear when both ends are set', () => {
    expect(isLinear({ startChainageKm: 0, endChainageKm: 12.5 })).toBe(true);
    expect(isLinear({ startChainageKm: 0, endChainageKm: null })).toBe(false);
    expect(isLinear({ startChainageKm: undefined, endChainageKm: 4 })).toBe(false);
    expect(isLinear({})).toBe(false);
  });

  it('cuts the stretch of a segment out of the line, for the 8 px defect line', () => {
    const part = lineBetween(L3, 0, 4, 1, 3);
    near(part[0], 30.0, 31.0053868);
    near(part[1], 30.0, 31.01); // the bend in between
    expect(part).toHaveLength(3);
    near(part[2], placeOnLine(L3, 0, 4, 3)!.lat, placeOnLine(L3, 0, 4, 3)!.lng);
    expect(lineBetween(L3, 0, 4, 0.5, 1).length).toBe(2);
    expect(lineBetween([[30, 31]], 0, 4, 1, 2)).toEqual([]);
  });
});
