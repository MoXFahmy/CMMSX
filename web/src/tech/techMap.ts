import type { TFunction } from 'i18next';
import dayjs, { type Dayjs } from 'dayjs';
import { distanceM, roundDistance, type LatLng } from '@/map/geo';
import { oldShell, type Fix, type FixOptions } from '@/map/gps';
import { byDistance, walkingOrder } from '@/map/nearest';
import { fixMessage, positionLine, roughNote } from '@/map/position';
import { chainageText } from '@/pages/work/workSpot';
import { inChip, type Chip } from './groups';
import type { TechJob, TechMapData, TechPlaces } from './types';

/**
 * 0.42.0 (§6): the phone's map, pure. Which jobs show for a chip and which are not on the map; nearest first and the walking order of a
 * round from one fix (a straight-line guide, never a route); directions; what to suggest at a long-pressed spot; the two changes the map
 * queues. The fix for Nearest first and the walking order is only ever an argument here: it is never queued or sent. Texts come from the
 * `map` and `techMap` sections of the locales.
 */

/** A job with its point on the map (null when the map answer has none for it, or has not loaded). */
export type JobPoint = { job: TechJob; point: LatLng | null; src: number | null };

const pointOf = (lat: number | null | undefined, lng: number | null | undefined): LatLng | null => (lat != null && lng != null ? { lat, lng } : null);

const jobRow = (jobId: string, map: TechMapData | undefined) => map?.jobs.find((r) => r[0] === jobId);

/** A job's point on the map, or null. */
export function jobPoint(jobId: string, map: TechMapData | undefined): LatLng | null {
  const r = jobRow(jobId, map);
  return r ? pointOf(r[1], r[2]) : null;
}

/** Each job with its point from the map answer. */
export function located(jobs: TechJob[], map: TechMapData | undefined): JobPoint[] {
  const rows = new Map((map?.jobs ?? []).map((r) => [r[0], r]));
  return jobs.map((job) => {
    const r = rows.get(job.id);
    return { job, point: r ? pointOf(r[1], r[2]) : null, src: r?.[3] ?? null };
  });
}

/** The chip's jobs: those with a point (on the map) and those without (named under it). */
export function jobsForChip(jobs: TechJob[], map: TechMapData | undefined, chip: Chip, now: Dayjs = dayjs()): { onMap: JobPoint[]; notOnMap: TechJob[] } {
  const shown = located(jobs.filter((j) => inChip(j, chip, now)), map);
  return { onMap: shown.filter((x) => x.point !== null), notOnMap: shown.filter((x) => x.point === null).map((x) => x.job) };
}

/** "Not on the map: WO-12, WO-15", or null when every job shows. */
export function notOnMapText(jobs: TechJob[], t: TFunction): string | null {
  return jobs.length === 0 ? null : t('techMap.notOnMap', { list: jobs.map((j) => j.number).join(t('map.comma')) });
}

/** Nearest first from the fix; the ones without a point last. */
export const nearestFirst = <T extends { point: LatLng | null }>(items: T[], fix: LatLng): T[] => byDistance(fix, items);

/** The nearest one with a point, or null when none has one. */
export const openTheNearest = <T extends { point: LatLng | null }>(items: T[], fix: LatLng): T | null =>
  nearestFirst(items, fix).find((x) => x.point !== null) ?? null;

/** A round's stop: its asset, its point (null without one) and its place in the round's sequence. */
export type RoundStop = { id: string; assetNumber: string; name: string; point: LatLng | null; sequence: number };

/** A round's assets in sequence, with their points from the map answer. */
export function roundStops(job: TechJob, map: TechMapData | undefined): RoundStop[] {
  const rows = new Map((map?.roundAssets ?? []).filter((r) => r[0] === job.id).map((r) => [r[1], r]));
  return job.roundAssets.map((a, sequence) => {
    const r = rows.get(a.id);
    return { id: a.id, assetNumber: a.assetNumber, name: a.name, point: r ? pointOf(r[2], r[3]) : null, sequence };
  });
}

/** Nearest-neighbour from the fix over the stops with a point, the rest after in sequence; each hop and the total in metres. */
export const roundOrder = (stops: RoundStop[], fix: LatLng) => walkingOrder(fix, stops);

/** "960 m" under 1 km (rounded to 10), else "1.5 km". */
export function distanceLabel(m: number, t: TFunction): string {
  const d = roundDistance(m);
  return d.unit === 'm' ? t('map.metres', { n: d.value }) : t('map.km', { n: d.value });
}

/** The way to a point, in Google Maps. */
export const directionsUrl = (lat: number, lng: number): string => `https://www.google.com/maps/dir/?api=1&destination=${lat},${lng}`;

/** Opens the directions outside the app, without handing this page to it. */
export function openDirections(lat: number, lng: number): void {
  window.open(directionsUrl(lat, lng), '_blank', 'noopener');
}

const NEAR_ASSET_M = 100;
const NEAR_LOCATION_M = 500;
const MAX_ASSETS = 5;

export type Suggestions = {
  /** Up to 5 assets with a position of their own within 100 m, nearest first. */
  assets: { id: string; assetNumber: string; name: string; siteId: string; distanceM: number }[];
  /** The nearest location with a position of its own within 500 m. */
  location: { id: string; name: string; path: string | null; siteId: string; distanceM: number } | null;
  /** The nearest of my sites with a position, else my only site, else none (the form asks). */
  siteId: string | null;
};

/** What to offer at a long-pressed spot: names from the phone's places, points from the map answer. */
export function suggestionsAt(at: LatLng, map: TechMapData | undefined, places: TechPlaces | undefined): Suggestions {
  const assetsById = new Map((places?.assets ?? []).map((a) => [a.id, a]));
  const assets = (map?.assets ?? [])
    .flatMap(([id, lat, lng]) => {
      const a = assetsById.get(id);
      const m = distanceM(at, { lat, lng });
      return a && m <= NEAR_ASSET_M ? [{ id, assetNumber: a.assetNumber, name: a.name, siteId: a.siteId, distanceM: m }] : [];
    })
    .sort((x, y) => x.distanceM - y.distanceM || x.assetNumber.localeCompare(y.assetNumber))
    .slice(0, MAX_ASSETS);
  const locationsById = new Map((places?.locations ?? []).map((l) => [l.id, l]));
  const location = (map?.locations ?? [])
    .flatMap(([id, lat, lng]) => {
      const l = locationsById.get(id);
      const m = distanceM(at, { lat, lng });
      return l && m <= NEAR_LOCATION_M ? [{ id, name: l.name, path: l.path ?? null, siteId: l.siteId, distanceM: m }] : [];
    })
    .sort((x, y) => x.distanceM - y.distanceM)[0] ?? null;
  const site = (map?.sites ?? []).map(([id, lat, lng]) => ({ id, m: distanceM(at, { lat, lng }) })).sort((x, y) => x.m - y.m)[0];
  const siteId = site?.id ?? (places?.sites?.length === 1 ? places.sites[0].id : null);
  return { assets, location, siteId };
}

/** The place a request from the map is sent with (requestPlace's input): the picked asset, else the picked location; null with neither. */
export function reportPlace(s: { asset?: { id: string; siteId: string } | null; location?: { id: string; siteId: string } | null }):
  { kind: 'asset' | 'location'; siteId: string; assetId: string | null; locationId: string | null } | null {
  if (s.asset) return { kind: 'asset', siteId: s.asset.siteId, assetId: s.asset.id, locationId: null };
  if (s.location) return { kind: 'location', siteId: s.location.siteId, assetId: null, locationId: s.location.id };
  return null;
}

/**
 * Why there is no position: an app older than 0.42.0 can't ask for one; otherwise the fix's reason. Null for a good fix. The phone has no
 * Pick on map, so its own words (techMap.*) never send the technician there; refused permission, no signal and a timeout read as on the web.
 */
export function fixReason(fix: Fix, userAgent: string, t: TFunction): string | null {
  if (fix.ok) return null;
  if (oldShell(userAgent)) return t('techMap.updateApp');
  switch (fix.reason) {
    case 'tooRough': return t('techMap.gpsTooRough', { n: fix.accuracyM ?? 0 });
    case 'approximate': return t('techMap.preciseLocation');
    case 'oldApp': return t('techMap.updateApp');
    default: return fixMessage(fix, t);
  }
}

type Point = { lat: number; lng: number; accuracyM: number };

/** What a fix for measuring needs: the device (getFix), who asks (the user agent, for an old app shell) and the words. */
export type MeasureDeps = { getFix: (o?: FixOptions) => Promise<Fix>; userAgent: string; t: TFunction };

/**
 * One fix for measuring distances (Check in, Nearest first, Walking order): any accuracy is kept, rough or approximate, with its
 * whole-metre accuracy (D14, C13: check-in judges "near" with it). Only refused permission, no signal, a timeout or an old app say why.
 * The positions rule (Set to my position) still refuses a rough one: it asks getFix without this option.
 */
export async function measureFix(deps: MeasureDeps): Promise<{ fix: Point } | { why: string }> {
  const fix = await deps.getFix({ refuseRough: false });
  if (fix.ok) return { fix: { lat: fix.lat, lng: fix.lng, accuracyM: fix.accuracyM } };
  return { why: fixReason(fix, deps.userAgent, deps.t) ?? '' };
}

/** Check in on a job with one fix: queues `checkin.add` whatever its accuracy (the server keeps only the distance); else returns why not. */
export async function pressCheckIn(jobId: string, deps: MeasureDeps & { add: (c: ReturnType<typeof checkInChange>) => Promise<void> }): Promise<string | null> {
  const m = await measureFix(deps);
  if ('why' in m) return m.why;
  await deps.add(checkInChange(jobId, m.fix));
  return null;
}

/** The phone's position for an asset or a location (no job): the point and its accuracy in whole metres, rounded up. */
export const positionSetChange = (kind: 'asset' | 'location', id: string, fix: Point) =>
  ({ type: 'position.set' as const, payload: { kind, id, latitude: fix.lat, longitude: fix.lng, accuracyM: Math.ceil(fix.accuracyM) } });

/** A check-in on a job: the point and its accuracy in whole metres, rounded up. The server keeps only the distance. */
export const checkInChange = (workOrderId: string, fix: Point) =>
  ({ type: 'checkin.add' as const, workOrderId, payload: { latitude: fix.lat, longitude: fix.lng, accuracyM: Math.ceil(fix.accuracyM) } });

const km3 = (v: number | ''): number | null => (v === '' || !Number.isFinite(Number(v)) ? null : Math.round(Number(v) * 1000) / 1000);
const degrees6 = (v: number): number => Number(v.toFixed(6));

/** The spot and chainage a new request or work order may carry (docs/API.md). */
export type SpotPayload = { latitude?: number | null; longitude?: number | null; chainageFromKm?: number | null; chainageToKm?: number | null };

/** What a new request or work order adds for the spot and the chainage: nothing with neither, else all four (sending any sets all four). */
export function spotFields(f: { spot: LatLng | null; from: number | ''; to: number | '' }): SpotPayload {
  const fromKm = km3(f.from);
  const toKm = km3(f.to);
  if (!f.spot && fromKm === null && toKm === null) return {};
  return { latitude: f.spot ? degrees6(f.spot.lat) : null, longitude: f.spot ? degrees6(f.spot.lng) : null, chainageFromKm: fromKm, chainageToKm: toKm };
}

/** "At 7.250 km" or "3.100–3.400 km (300 m)" for a job with chainage; null otherwise. */
export function jobChainage(jobId: string, map: TechMapData | undefined, t: TFunction): string | null {
  const r = jobRow(jobId, map);
  return r ? chainageText(r[4], r[5], t) : null;
}

/** Whether an asset is linear, as the map answer knows it (its line, or its own point's flag). */
export const linearAsset = (assetId: string | null | undefined, map: TechMapData | undefined): boolean =>
  !!assetId && !!map && (map.lines.some((l) => l[0] === assetId) || map.assets.some((a) => a[0] === assetId && a[3]));

/** A queued or just-sent change, as the map reads it. */
type Change = { type: string; workOrderId?: string; at: string; payload?: unknown };
const later = (a: string, b: string) => !(Date.parse(a) <= Date.parse(b));

/** My latest check-in on a job: the server's, or one pressed since (its distance measured on the phone, as the server will). */
export function checkInShown(jobId: string, map: TechMapData | undefined, changes: Change[]): { at: string; distanceM: number } | null {
  const server = map?.checkIns.find((c) => c[0] === jobId);
  let shown = server ? { at: server[1], distanceM: Math.round(server[2]) } : null;
  const point = jobPoint(jobId, map);
  if (!point) return shown;
  for (const c of changes) {
    if (c.type !== 'checkin.add' || c.workOrderId !== jobId) continue;
    const p = c.payload as { latitude?: number; longitude?: number } | null | undefined;
    if (p?.latitude == null || p.longitude == null || (shown && !later(c.at, shown.at))) continue;
    shown = { at: c.at, distanceM: Math.round(distanceM(point, { lat: p.latitude, lng: p.longitude })) };
  }
  return shown;
}

/** An asset's or location's position: the phone's one set last (with its time and accuracy), else its own from the map answer. */
export function shownPosition(kind: 'asset' | 'location', id: string, map: TechMapData | undefined, changes: Change[]):
  { lat: number; lng: number; at?: string; accuracyM?: number } | null {
  let mine: { lat: number; lng: number; at: string; accuracyM: number } | null = null;
  for (const c of changes) {
    if (c.type !== 'position.set') continue;
    const p = c.payload as { kind?: string; id?: string; latitude?: number; longitude?: number; accuracyM?: number } | null | undefined;
    if (p?.kind !== kind || p.id !== id || p.latitude == null || p.longitude == null || (mine && !later(c.at, mine.at))) continue;
    mine = { lat: p.latitude, lng: p.longitude, at: c.at, accuracyM: p.accuracyM ?? 0 };
  }
  if (mine) return mine;
  const own = kind === 'asset' ? map?.assets.find((a) => a[0] === id) : map?.locations.find((l) => l[0] === id);
  return own ? { lat: own[1], lng: own[2] } : null;
}

/**
 * The position card's words: "Exact" for its own position; for one set from this phone, how and when ("Exact · from the phone, ±9 m,
 * 6 Dec 2026") with the rough note at 50 m or worse. Null without a position.
 */
export function positionWords(shown: ReturnType<typeof shownPosition>, t: TFunction, formatDate: (iso: string) => string): { line: string; rough: string | null } | null {
  if (!shown) return null;
  if (!shown.at) return { line: t('map.exact'), rough: null };
  const mine = { positionSource: 'Gps' as const, positionAccuracyM: shown.accuracyM ?? null, positionSetAt: shown.at };
  return { line: positionLine(mine, t, formatDate), rough: roughNote(mine, t) };
}

/** The spot of a report from the map (0.42.0), from the place page's history state; null for anything else. */
export function reportFromState(state: unknown): LatLng | null {
  const r = (state as { report?: { lat?: unknown; lng?: unknown } } | null | undefined)?.report;
  return r && typeof r.lat === 'number' && typeof r.lng === 'number' ? { lat: r.lat, lng: r.lng } : null;
}

/**
 * What the map view shows: the map once one is kept; offline with none, "Connect once…"; online, a loader while the answer comes (or a
 * retry runs), and "The map couldn't load" with Try again after a failure.
 */
export function mapViewShows(p: { map: TechMapData | undefined; online: boolean; failed: boolean; busy: boolean }): 'map' | 'loading' | 'failed' | 'connectOnce' {
  if (p.map) return 'map';
  if (!p.online) return 'connectOnce';
  return p.failed && !p.busy ? 'failed' : 'loading';
}

/** What the map says when MapLibre can't load: offline, that it needs a connection once (its files are kept from the first open). */
export const loadFailedKey = (online: boolean): string => (online ? 'map.loadFailed' : 'techMap.connectOnce');
