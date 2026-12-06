import { describe, expect, it } from 'vitest';
import { inPolygon, inRectangle, MAX_CORNERS, selectInShape } from './select';

const p = (lat: number, lng: number) => ({ lat, lng });

describe('area select', () => {
  it('finds points inside a rectangle given by any two opposite corners', () => {
    expect(inRectangle(p(30.005, 31.005), p(30.0, 31.0), p(30.01, 31.01))).toBe(true);
    expect(inRectangle(p(30.005, 31.005), p(30.01, 31.01), p(30.0, 31.0))).toBe(true);
    expect(inRectangle(p(30.005, 31.02), p(30.0, 31.0), p(30.01, 31.01))).toBe(false);
    expect(inRectangle(p(30.0, 31.0), p(30.0, 31.0), p(30.01, 31.01))).toBe(true); // on the edge counts
  });

  it('uses ray casting for a polygon, so a point in the notch of a concave shape is outside', () => {
    // A "U": the notch is the middle top, lat 30.004–30.01 between lng 31.004 and 31.006.
    const u = [p(30.0, 31.0), p(30.0, 31.01), p(30.01, 31.01), p(30.01, 31.006), p(30.004, 31.006), p(30.004, 31.004), p(30.01, 31.004), p(30.01, 31.0)];
    expect(inPolygon(p(30.002, 31.005), u)).toBe(true); // the bottom of the U
    expect(inPolygon(p(30.008, 31.002), u)).toBe(true); // the left arm
    expect(inPolygon(p(30.008, 31.005), u)).toBe(false); // in the notch
    expect(inPolygon(p(30.02, 31.005), u)).toBe(false); // outside
  });

  it('takes polygons of 3 to 100 corners', () => {
    expect(MAX_CORNERS).toBe(100);
    expect(inPolygon(p(30.001, 31.001), [p(30.0, 31.0), p(30.01, 31.01)])).toBe(false);
    const ring = (n: number) => Array.from({ length: n }, (_, i) => p(30 + 0.01 * Math.sin((2 * Math.PI * i) / n), 31 + 0.01 * Math.cos((2 * Math.PI * i) / n)));
    expect(inPolygon(p(30, 31), ring(100))).toBe(true);
    expect(inPolygon(p(30, 31), ring(101))).toBe(false);
  });

  it('selects the points in a shape and says when there are more than 500', () => {
    const points = Array.from({ length: 501 }, (_, i) => ({ id: `w${i}`, point: p(30.001 + i * 0.00001, 31.001) }));
    const rect = { kind: 'rectangle' as const, a: p(30.0, 31.0), b: p(30.01, 31.01) };
    const all = selectInShape(points, rect);
    expect(all.ids).toHaveLength(501);
    expect(all.tooMany).toBe(true);
    const some = selectInShape(points.slice(0, 500), rect);
    expect(some.tooMany).toBe(false);
    const poly = selectInShape([{ id: 'in', point: p(30.002, 31.005) }, { id: 'out', point: p(30.5, 31.5) }],
      { kind: 'polygon', corners: [p(30.0, 31.0), p(30.0, 31.01), p(30.01, 31.01), p(30.01, 31.0)] });
    expect(poly).toEqual({ ids: ['in'], tooMany: false });
    expect(selectInShape(points.slice(0, 3), rect, 2).tooMany).toBe(true);
  });
});
