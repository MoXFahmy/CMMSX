import { distanceM, type LatLng } from './geo';

/**
 * 0.42.0: linear assets, the same as the server's Chainage (server/FourC.Cmms.Core/Maps/Chainage.cs). Chainage is the distance along a
 * line from its start in km (3 decimals); a point of the line is placed by its share of the line's straight-line length, so the chainage
 * stays the truth and the drawing is scaled to it. A line is `[[lat, lng], …]`.
 */

/** The share (0 to 1) of the way from `startKm` to `endKm` that `km` is at, clamped; 0 for an empty range. */
export function fraction(startKm: number, endKm: number, km: number): number {
  if (endKm <= startKm) return 0;
  return Math.min(1, Math.max(0, (km - startKm) / (endKm - startKm)));
}

const at = (p: number[]): LatLng => ({ lat: p[0], lng: p[1] });

/** The segment lengths of a line in metres, and their sum. */
function lengths(points: number[][]): { each: number[]; total: number } {
  const each: number[] = [];
  for (let i = 0; i < points.length - 1; i++) each.push(distanceM(at(points[i]), at(points[i + 1])));
  return { each, total: each.reduce((s, l) => s + l, 0) };
}

/** Where `metres` from the start of the line falls: the segment index and the share of that segment. */
function locate(each: number[], metres: number): { i: number; t: number } {
  let remaining = metres;
  for (let i = 0; i < each.length; i++) {
    if (remaining > each[i] && i < each.length - 1) { remaining -= each[i]; continue; }
    return { i, t: each[i] <= 0 ? 0 : Math.min(1, Math.max(0, remaining / each[i])) };
  }
  return { i: each.length - 1, t: 1 };
}

const between = (points: number[][], i: number, t: number): LatLng => ({
  lat: points[i][0] + (points[i + 1][0] - points[i][0]) * t,
  lng: points[i][1] + (points[i + 1][1] - points[i][1]) * t,
});

/** The map point of a chainage on a line; null when the line has under 2 points or the range is empty. */
export function placeOnLine(points: number[][], startKm: number, endKm: number, km: number): LatLng | null {
  if (points.length < 2 || endKm <= startKm) return null;
  const { each, total } = lengths(points);
  if (total <= 0) return at(points[0]);
  const { i, t } = locate(each, fraction(startKm, endKm, km) * total);
  return between(points, i, t);
}

/** A job's point on the line: its chainage, or the middle of its segment when it has an end. */
export function workPlace(points: number[][], startKm: number, endKm: number, fromKm: number, toKm?: number | null): LatLng | null {
  return placeOnLine(points, startKm, endKm, toKm == null ? fromKm : (fromKm + toKm) / 2);
}

/**
 * The stretch of the line from `fromKm` to `toKm` (a segment defect, drawn as a thick line): its two ends and every bend between them.
 * Empty when the line can't be placed.
 */
export function lineBetween(points: number[][], startKm: number, endKm: number, fromKm: number, toKm: number): LatLng[] {
  const first = placeOnLine(points, startKm, endKm, fromKm);
  const last = placeOnLine(points, startKm, endKm, toKm);
  if (!first || !last) return [];
  const { each, total } = lengths(points);
  if (total <= 0) return [first, last];
  const a = locate(each, fraction(startKm, endKm, fromKm) * total);
  const b = locate(each, fraction(startKm, endKm, toKm) * total);
  // The bends are the points after the first end's segment, up to and including the start of the last end's segment.
  const bends: LatLng[] = [];
  for (let k = a.i + 1; k <= b.i; k++) bends.push(at(points[k]));
  return [first, ...bends, last];
}

/** A chainage as text: 3 decimals ("7.250"). */
export const formatKm = (km: number): string => km.toFixed(3);

/** A segment's ends as text and its length in whole metres. */
export function segment(fromKm: number, toKm: number): { from: string; to: string; metres: number } {
  return { from: formatKm(fromKm), to: formatKm(toKm), metres: Math.round((toKm - fromKm) * 1000) };
}

/** An asset is linear when it has both a start and an end chainage. */
export function isLinear(a: { startChainageKm?: number | null; endChainageKm?: number | null }): boolean {
  return a.startChainageKm != null && a.endChainageKm != null;
}
