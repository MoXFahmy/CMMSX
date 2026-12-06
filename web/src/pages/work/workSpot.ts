import type { TFunction } from 'i18next';
import { formatKm, isLinear, segment } from '@/map/chainage';

/**
 * 0.42.0: the spot and the chainage on work orders and requests, the pure rules. Chainage shows only when maps are on and the chosen asset is
 * linear; the form sends the four values with `managesSpot` only while maps are on, so with maps off nothing saved is touched.
 */

/** Chainage is offered for a linear asset only, and only with maps on. */
export function chainageVisible(asset: { startChainageKm?: number | null; endChainageKm?: number | null } | null | undefined, mapsOn: boolean): boolean {
  return mapsOn && !!asset && isLinear(asset);
}

/** What the forms hold: the tapped spot, the chainage boxes ('' while empty) and whether the chosen asset is linear. */
export type SpotForm = { spot: { lat: number; lng: number } | null; from: number | ''; to: number | ''; linear: boolean;
  /** The chosen asset could not be read (still loading, or the load failed): its chainage is kept as the form holds it, never cleared. */
  assetUnknown?: boolean };

const km = (v: number | ''): number | null => (v === '' || !Number.isFinite(Number(v)) ? null : Math.round(Number(v) * 1000) / 1000);
const degrees = (v: number): number => Number(v.toFixed(6));

/** The fields to add to the body: `{}` with maps off (a saved spot and chainage stay), else the four values with the flag (empty = cleared). */
export function spotBody(form: SpotForm, mapsOn: boolean): Record<string, unknown> {
  if (!mapsOn) return {};
  return {
    managesSpot: true,
    latitude: form.spot ? degrees(form.spot.lat) : null,
    longitude: form.spot ? degrees(form.spot.lng) : null,
    chainageFromKm: form.linear || form.assetUnknown ? km(form.from) : null,
    chainageToKm: form.linear || form.assetUnknown ? km(form.to) : null,
  };
}

/** "At 7.250 km" for a point, "3.100–3.400 km (300 m)" for a stretch; null when there is no chainage. */
export function chainageText(from: number | null | undefined, to: number | null | undefined, t: TFunction): string | null {
  if (from == null) return null;
  if (to == null) return t('map.atKm', { km: formatKm(from) });
  const s = segment(from, to);
  return t('map.segmentKm', { from: s.from, to: s.to, m: s.metres });
}

/** The statuses the map's work layer shows (API.md: open work only). */
export const OPEN_ON_MAP: readonly string[] = ['Open', 'InProgress', 'OnHold'];

/**
 * Final review F9: "Show on map" for a work order, with its site (the map's work layer is per site, so the link opens that site for the view);
 * none for work the map doesn't show (completed, closed, cancelled).
 */
export const workOnMapLink = (w: { id: string; siteId: string; status: string }): string | null =>
  OPEN_ON_MAP.includes(w.status) ? `/map?workOrderId=${encodeURIComponent(w.id)}&siteId=${encodeURIComponent(w.siteId)}` : null;
