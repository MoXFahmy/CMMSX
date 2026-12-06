import { describe, expect, it } from 'vitest';
import { addPoint, MAX_LINE_POINTS, movePoint, undoPoint } from './linePoints';

/** 0.42.0 (§7): the points of a line being drawn: at most 1,000, kept to 6 decimals, [lat, lng]. */
describe('line points', () => {
  it('adds a clicked point to the end, rounded to 6 decimals', () => {
    expect(addPoint([[30, 31]], { lat: 30.12345678, lng: 31.98765432 })).toEqual([[30, 31], [30.123457, 31.987654]]);
  });

  it('stops at 1,000 points', () => {
    const full = Array.from({ length: MAX_LINE_POINTS }, (_, i) => [30 + i / 1e5, 31] as [number, number]);
    expect(MAX_LINE_POINTS).toBe(1000);
    expect(addPoint(full, { lat: 31, lng: 32 })).toBe(full);
  });

  it('moves one point and undoes the last', () => {
    const pts: [number, number][] = [[30, 31], [30.1, 31.1], [30.2, 31.2]];
    expect(movePoint(pts, 1, { lat: 30.5, lng: 31.5 })).toEqual([[30, 31], [30.5, 31.5], [30.2, 31.2]]);
    expect(undoPoint(pts)).toEqual([[30, 31], [30.1, 31.1]]);
    expect(undoPoint([])).toEqual([]);
  });
});
