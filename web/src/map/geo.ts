/**
 * 0.42.0: the pure rules for a position on the earth (WGS 84 decimal degrees), the same as the server's Geo
 * (server/FourC.Cmms.Core/Maps/Geo.cs) and the phone's: the shared test values hold on all three.
 */
export type LatLng = { lat: number; lng: number };

/** The mean earth radius in metres (IUGG), the one every distance in CMX uses. */
export const EARTH_RADIUS_M = 6371008.8;

const RAD = Math.PI / 180;

/** The haversine distance in metres between two points. */
export function distanceM(a: LatLng, b: LatLng): number {
  const dLat = (b.lat - a.lat) * RAD;
  const dLng = (b.lng - a.lng) * RAD;
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(a.lat * RAD) * Math.cos(b.lat * RAD) * Math.sin(dLng / 2) ** 2;
  return 2 * EARTH_RADIUS_M * Math.asin(Math.min(1, Math.sqrt(h)));
}

const inLatitude = (v: number) => Number.isFinite(v) && v >= -90 && v <= 90;
const inLongitude = (v: number) => Number.isFinite(v) && v >= -180 && v <= 180;

/** True when both values are set, finite, in range, and not both 0 (0, 0 is in the sea: no position). */
export function isPosition(lat?: number | null, lng?: number | null): boolean {
  return typeof lat === 'number' && typeof lng === 'number' && inLatitude(lat) && inLongitude(lng) && !(lat === 0 && lng === 0);
}

/** A degree value as the server sends it to maps: 5 decimals (about 1 m), halves away from zero. */
export function round5(v: number): number {
  const r = Math.round(Math.abs(v) * 1e5) / 1e5;
  return v < 0 ? -r : r;
}

/** A distance for people: under 1 km in metres rounded to 10, otherwise in km with 1 decimal. */
export function roundDistance(m: number): { unit: 'm' | 'km'; value: number } {
  const metres = Math.round(m / 10) * 10;
  if (metres < 1000) return { unit: 'm', value: metres };
  return { unit: 'km', value: Math.round(m / 100) / 10 };
}
