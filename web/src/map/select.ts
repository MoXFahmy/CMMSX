import type { LatLng } from './geo';

/** 0.42.0: area select on the map (a rectangle or a drawn polygon) to give several jobs at once. Plain degrees: shapes are a few km at most. */

/** The most corners a drawn polygon may have. */
export const MAX_CORNERS = 100;
/** The most jobs one area select gives at once. */
export const MAX_SELECTED = 500;

export type Shape = { kind: 'rectangle'; a: LatLng; b: LatLng } | { kind: 'polygon'; corners: LatLng[] };

/** True when `p` is inside the rectangle with opposite corners `a` and `b` (either way round), its edge included. */
export function inRectangle(p: LatLng, a: LatLng, b: LatLng): boolean {
  return p.lat >= Math.min(a.lat, b.lat) && p.lat <= Math.max(a.lat, b.lat) && p.lng >= Math.min(a.lng, b.lng) && p.lng <= Math.max(a.lng, b.lng);
}

/** True when `p` is inside the polygon (ray casting, so concave shapes work); false for under 3 or over 100 corners. */
export function inPolygon(p: LatLng, corners: LatLng[]): boolean {
  if (corners.length < 3 || corners.length > MAX_CORNERS) return false;
  let inside = false;
  for (let i = 0, j = corners.length - 1; i < corners.length; j = i++) {
    const a = corners[i];
    const b = corners[j];
    if ((a.lat > p.lat) !== (b.lat > p.lat) && p.lng < ((b.lng - a.lng) * (p.lat - a.lat)) / (b.lat - a.lat) + a.lng) inside = !inside;
  }
  return inside;
}

/** The ids of the points inside the shape, and whether there are more than `max` (the give is then refused, not cut short). */
export function selectInShape(points: { id: string; point: LatLng }[], shape: Shape, max = MAX_SELECTED): { ids: string[]; tooMany: boolean } {
  const inside = shape.kind === 'rectangle' ? (p: LatLng) => inRectangle(p, shape.a, shape.b) : (p: LatLng) => inPolygon(p, shape.corners);
  const ids = points.filter((x) => inside(x.point)).map((x) => x.id);
  return { ids, tooMany: ids.length > max };
}
