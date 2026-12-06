import type { TFunction } from 'i18next';
import type { HealthBand } from '@/api/types';
import type { LatLng } from '@/map/geo';
import type { AssetPointRow, PermitPointRow, WorkPointRow } from '@/map/layers';
import { durationText, minutesLeft } from '@/pages/permits/permits';

/**
 * 0.42.0 (§3): the Map page's pure parts: the list of what is in view beside the map, the record an address focuses on, the rows the
 * map answers turn into, the cap of each layer, and where "{0} not on the map" leads (the same list with the same filters).
 */

/** The most rows the list beside the map shows; past it, "Zoom in to see more". */
export const IN_VIEW_MAX = 200;

/** The map's view in plain degrees (MapLibre's bounds, unwrapped): west may be greater than east across the 180th meridian. */
export type Bounds = { west: number; south: number; east: number; north: number };

export type Layer = 'assets' | 'work' | 'permits';

/** The work layer's filters (GET /api/map/work): due against the organization's day, lists of names, one trade, team and person. */
export type Due = 'all' | 'overdue' | 'today' | 'week';
export type WorkFilters = {
  siteId: string | null; due: Due; type: string[]; priority: string[]; tradeId: string | null; teamId: string | null; employeeId: string | null; unassigned: boolean;
};

const wrap = (lng: number) => (lng >= -180 && lng <= 180 ? lng : ((((lng + 180) % 360) + 360) % 360) - 180);

/** MapLibre's bounds as plain degrees: longitudes back in -180..180, or the whole world when the view spans it. */
export function viewBounds(west: number, south: number, east: number, north: number): Bounds {
  if (east - west >= 360) return { west: -180, south, east: 180, north };
  return { west: wrap(west), south, east: wrap(east), north };
}

/** True when the point is inside the view, its edge included; a view across the 180th meridian has west > east. */
export function inBounds(p: LatLng, b: Bounds): boolean {
  if (p.lat < b.south || p.lat > b.north) return false;
  return b.west <= b.east ? p.lng >= b.west && p.lng <= b.east : p.lng >= b.west || p.lng <= b.east;
}

/** The first 200 rows in view, and whether more are; every row (first 200) when the map has no bounds (MapLibre could not load). */
export function inView<T extends { point: LatLng }>(rows: T[], bounds: Bounds | null): { rows: T[]; more: boolean } {
  const shown: T[] = [];
  for (const row of rows) {
    if (bounds && !inBounds(row.point, bounds)) continue;
    if (shown.length === IN_VIEW_MAX) return { rows: shown, more: true };
    shown.push(row);
  }
  return { rows: shown, more: false };
}

/** The record to focus, and (final review F9) the site its link names: the map opens on that site for this view, whatever the site switch says. */
export type Focus = { kind: 'asset' | 'location' | 'workOrder'; id: string; siteId?: string };

/** The record "Show on map" asked for (`?assetId=`, `?locationId=`, `?workOrderId=`), or null. */
export function focusFrom(params: URLSearchParams): Focus | null {
  const keys = [['assetId', 'asset'], ['locationId', 'location'], ['workOrderId', 'workOrder']] as const;
  for (const [key, kind] of keys) {
    const id = params.get(key);
    const siteId = params.get('siteId');
    if (id) return siteId ? { kind, id, siteId } : { kind, id };
  }
  return null;
}

/** Final review F9: the job a link asked for isn't in the work answer once it came (capped, or no longer open): say so rather than fit the layer. */
export const focusJobMissing = (focus: Focus | null, work: { id: string }[], answered: boolean): boolean =>
  focus?.kind === 'workOrder' && answered && !work.some((r) => r.id === focus.id);

export type AssetRow = { id: string; number: string; point: LatLng; status: string; band: HealthBand | null; to: string };
export type WorkRow = {
  id: string; number: string; point: LatLng; status: string; priority: string; dueDate: string | null; overdue: boolean; assigned: boolean; src: number; to: string;
};
export type PermitRow = { id: string; number: string; workOrderId: string; point: LatLng; status: string; validTo: string | null; src: number; to: string };

export const assetRows = (rows: AssetPointRow[]): AssetRow[] =>
  rows.map(([id, number, lat, lng, status, band]) => ({ id, number, point: { lat, lng }, status, band, to: `/assets/${id}` }));

export const workRows = (rows: WorkPointRow[]): WorkRow[] =>
  rows.map(([id, number, lat, lng, status, priority, dueDate, overdue, assigned, src]) =>
    ({ id, number, point: { lat, lng }, status, priority, dueDate, overdue, assigned, src, to: `/work-orders/${id}` }));

export const permitRows = (rows: PermitPointRow[]): PermitRow[] =>
  rows.map(([id, number, workOrderId, lat, lng, status, validTo, src]) => ({ id, number, workOrderId, point: { lat, lng }, status, validTo, src, to: `/permits/${id}` }));

const CAPS: Record<Layer, number> = { assets: 30_000, work: 5_000, permits: 2_000 };

/** The most points a layer's answer holds (the server's MapCaps); `truncated` says it was cut there. */
export const truncatedCap = (layer: Layer): number => CAPS[layer];

/** The calendar day ("YYYY-MM-DD") at `now` in the organization's time zone (the browser's when it has none or an unknown one). */
export function dayIn(now: Date, zone?: string): string {
  try { return new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now); } catch {
    return new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
  }
}

/** "YYYY-MM-DD" plus whole days, as plain calendar arithmetic (no time zone involved). */
function addDays(day: string, days: number): string {
  const d = new Date(`${day}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/**
 * The list behind "{0} not on the map", with the layer's filters as that list reads them. `today` is the organization's day (D12): Overdue is
 * due before today, This week today through a week from today, as the map answer counts them.
 */
export function notOnMapLink(layer: Layer, filters: { siteId: string | null } | WorkFilters, today: string): string {
  const q = new URLSearchParams();
  if (layer === 'permits') {
    if (filters.siteId) q.set('site', filters.siteId);
  } else if (layer === 'assets' || !('due' in filters)) {
    if (filters.siteId) q.set('siteId', filters.siteId);
  } else {
    const f = filters;
    if (f.siteId) q.set('siteId', f.siteId);
    if (f.type.length) q.set('type', f.type.join(','));
    if (f.priority.length) q.set('priority', f.priority.join(','));
    if (f.tradeId) q.set('tradeId', f.tradeId);
    if (f.teamId) q.set('teamId', f.teamId);
    if (f.employeeId) q.set('assigneeId', f.employeeId);
    if (f.due === 'today') { q.set('dueFrom', today); q.set('dueTo', today); }
    if (f.due === 'week') { q.set('dueFrom', today); q.set('dueTo', addDays(today, 7)); }
    if (f.due === 'overdue') q.set('dueTo', addDays(today, -1));
    if (f.unassigned) q.set('view', 'unassigned');
  }
  const path = layer === 'assets' ? '/assets' : layer === 'work' ? '/work-orders' : '/permits';
  const query = q.toString();
  return query ? `${path}?${query}` : path;
}

/** An issued permit's popup line, "Ends in 1 h 20 min" (the map's word, not the permit pages' "ends in"); nothing once it has ended. */
export function permitEndsIn(validTo: string, now: Date, t: TFunction): string | null {
  const minutes = minutesLeft(validTo, now);
  return minutes > 0 ? t('map.endsIn', { time: durationText(minutes, t) }) : null;
}
