import { describe, expect, it } from 'vitest';
import { distanceM, EARTH_RADIUS_M, isPosition, round5, roundDistance } from './geo';

/** 0.42.0: the shared distances (the server's GeoTests use the same numbers, tolerance 0.01 m). */
describe('geo', () => {
  it('measures the four shared distances', () => {
    expect(EARTH_RADIUS_M).toBe(6371008.8);
    const cases: [number, number, number, number, number, number][] = [
      [30.0444, 31.2357, 31.2001, 29.9187, 179_984.6, 0.1],
      [30.0, 31.0, 30.0, 31.01, 962.98, 0.01],
      [30.0, 31.01, 30.01, 31.01, 1_111.95, 0.01],
      [30.0, 31.0, 30.0009, 31.0, 100.08, 0.01],
    ];
    for (const [lat1, lng1, lat2, lng2, metres, tolerance] of cases)
      expect(Math.abs(distanceM({ lat: lat1, lng: lng1 }, { lat: lat2, lng: lng2 }) - metres), `${lat1},${lng1} → ${lat2},${lng2}`).toBeLessThanOrEqual(tolerance);
  });

  it('knows a position as GeoTests.Is_position does: 0, 0, half pairs, out of range and NaN are none', () => {
    expect(isPosition(0, 0)).toBe(false);
    expect(isPosition(null, 31)).toBe(false);
    expect(isPosition(undefined, 31)).toBe(false);
    expect(isPosition(91, 31)).toBe(false);
    expect(isPosition(30, 181)).toBe(false);
    expect(isPosition(Number.NaN, 31)).toBe(false);
    expect(isPosition(30.0444, 31.2357)).toBe(true);
    expect(isPosition(-90, 180)).toBe(true);
  });

  it('rounds degrees to 5 decimals as the server sends them', () => {
    expect(round5(30.0444449)).toBe(30.04444);
    expect(round5(31.123456)).toBe(31.12346);
    expect(round5(-31.123456)).toBe(-31.12346);
  });

  it('shows a distance in metres rounded to 10 under 1 km, else in km with 1 decimal', () => {
    expect(roundDistance(954)).toEqual({ unit: 'm', value: 950 });
    expect(roundDistance(1049)).toEqual({ unit: 'km', value: 1.0 });
    expect(roundDistance(1234)).toEqual({ unit: 'km', value: 1.2 });
    expect(roundDistance(4)).toEqual({ unit: 'm', value: 0 });
  });
});
