import { distanceM, type LatLng } from './geo';

/**
 * 0.42.0: ordering by distance for the phone's walking order and the "nearest first" lists. A straight-line guide, not a route:
 * items without a point are never guessed at, they come after the others.
 */

/**
 * Nearest-neighbour from where the technician stands over the items with a point; then the items without one, in their sequence.
 * `hops` are the metres of each step of the walk (one per item with a point) and `totalM` their sum.
 */
export function walkingOrder<T extends { id: string; point: LatLng | null; sequence: number }>(from: LatLng, items: T[]): { order: T[]; hops: number[]; totalM: number } {
  const left = items.filter((x) => x.point !== null);
  const order: T[] = [];
  const hops: number[] = [];
  let here = from;
  while (left.length > 0) {
    let best = 0;
    let bestM = distanceM(here, left[0].point!);
    for (let i = 1; i < left.length; i++) {
      const m = distanceM(here, left[i].point!);
      if (m < bestM) { best = i; bestM = m; }
    }
    const [next] = left.splice(best, 1);
    order.push(next);
    hops.push(bestM);
    here = next.point!;
  }
  const without = items.filter((x) => x.point === null).sort((a, b) => a.sequence - b.sequence);
  return { order: [...order, ...without], hops, totalM: hops.reduce((s, h) => s + h, 0) };
}

/** Nearest first; items without a point last; items at the same distance keep their order. */
export function byDistance<T extends { point: LatLng | null }>(from: LatLng, items: T[]): T[] {
  return items
    .map((item, index) => ({ item, index, m: item.point ? distanceM(from, item.point) : Number.POSITIVE_INFINITY }))
    .sort((a, b) => (a.m === b.m ? a.index - b.index : a.m - b.m))
    .map((x) => x.item);
}
