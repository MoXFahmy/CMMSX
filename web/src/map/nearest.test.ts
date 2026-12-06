import { describe, expect, it } from 'vitest';
import { distanceM, type LatLng } from './geo';
import { byDistance, walkingOrder } from './nearest';

/** 0.42.0: the shared nearest-neighbour case from (30.0, 31.0) over A, B, C → A, C, B. */
const from: LatLng = { lat: 30.0, lng: 31.0 };
const A = { id: 'A', point: { lat: 30.0, lng: 31.002 }, sequence: 3 };
const B = { id: 'B', point: { lat: 30.0, lng: 31.010 }, sequence: 1 };
const C = { id: 'C', point: { lat: 30.0, lng: 31.005 }, sequence: 2 };
const X = { id: 'X', point: null, sequence: 5 };
const Y = { id: 'Y', point: null, sequence: 4 };

describe('walking order', () => {
  it('walks nearest-neighbour from where the technician stands', () => {
    expect(walkingOrder(from, [B, C, A]).order.map((x) => x.id)).toEqual(['A', 'C', 'B']);
  });

  it('puts items without a point after the walk, in their sequence', () => {
    expect(walkingOrder(from, [X, B, Y, C, A]).order.map((x) => x.id)).toEqual(['A', 'C', 'B', 'Y', 'X']);
  });

  it('gives each hop and the total in metres', () => {
    const r = walkingOrder(from, [X, B, C, A]);
    const hops = [distanceM(from, A.point), distanceM(A.point, C.point), distanceM(C.point, B.point)];
    expect(r.hops).toHaveLength(3);
    r.hops.forEach((h, i) => expect(Math.abs(h - hops[i])).toBeLessThanOrEqual(0.01));
    expect(Math.abs(r.totalM - hops.reduce((s, h) => s + h, 0))).toBeLessThanOrEqual(0.01);
  });

  it('walks nothing when nothing has a point', () => {
    expect(walkingOrder(from, [X, Y])).toEqual({ order: [Y, X], hops: [], totalM: 0 });
  });
});

describe('by distance', () => {
  it('orders nearest first, items without a point last, otherwise keeping their order', () => {
    expect(byDistance(from, [X, B, Y, C, A]).map((x) => x.id)).toEqual(['A', 'C', 'B', 'X', 'Y']);
    const twin = { id: 'A2', point: { ...A.point }, sequence: 9 };
    expect(byDistance(from, [twin, A]).map((x) => x.id)).toEqual(['A2', 'A']);
  });
});
