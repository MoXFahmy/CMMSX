import type { TFunction } from 'i18next';
import type { PositionSource } from '@/api/types';
import type { Fix } from './gps';

/**
 * 0.42.0 (§2): the words of a position and what a form sends for one, pure. A position's line says how it was set and when; an inherited
 * one says where it comes from; a phone's fix says what happened. Texts come from the `map` section of the locales.
 */
type Stored = { positionSource?: PositionSource | null; positionAccuracyM?: number | null; positionSetAt?: string | null };

/** "Exact · from the phone, ±8 m, 3 Dec" / "Exact · typed, 3 Dec": what is known of an own position (older ones have no source or date). */
export function positionLine(p: Stored, t: TFunction, formatDate: (iso: string) => string): string {
  const parts: string[] = [];
  if (p.positionSource) parts.push(t(`map.source.${p.positionSource}`, { n: p.positionAccuracyM ?? 0 }));
  if (p.positionSetAt) parts.push(formatDate(p.positionSetAt));
  return [t('map.exact'), ...(parts.length ? [parts.join(t('map.comma'))] : [])].join(' · ');
}

/** "From Packing Hall (approximate)": the point a record uses when it has none of its own. */
export const inheritedLine = (from: string, t: TFunction): string => t('map.fromApprox', { name: from });

/** "Rough position (±{0} m)" for a phone position of 50 m or worse; null otherwise. */
export function roughNote(p: Pick<Stored, 'positionSource' | 'positionAccuracyM'>, t: TFunction): string | null {
  return p.positionSource === 'Gps' && p.positionAccuracyM != null && p.positionAccuracyM >= 50 ? t('map.rough', { n: p.positionAccuracyM }) : null;
}

/** What a fix says: its accuracy (or the rough note), or why there is none. */
export function fixMessage(fix: Fix, t: TFunction): string {
  if (fix.ok) return fix.rough ? t('map.rough', { n: fix.accuracyM }) : t('map.within', { n: fix.accuracyM });
  switch (fix.reason) {
    case 'tooRough': return t('map.gpsTooRough', { n: fix.accuracyM ?? 0 });
    case 'approximate': return t('map.preciseLocation');
    case 'oldApp': return t('map.updateApp');
    default: return t('map.unavailable', { reason: t(`map.reason.${fix.reason}`) });
  }
}

/** The fields a form keeps for a position (the same names the API takes). */
export type PositionValues = {
  latitude: number | ''; longitude: number | '';
  positionSource: PositionSource | null; positionAccuracyM: number | null;
};

const round6 = (v: number) => Math.round(v * 1e6) / 1e6;

/** A box shows 6 decimals; a stored value with more is still the stored value until the person changes it. */
const keep = (shown: number | '', stored?: number | null): number | null =>
  shown === '' ? null : stored != null && round6(stored) === round6(Number(shown)) ? stored : shown;

/** True when the form still shows the loaded pair (to 6 decimals): the position has not been edited. */
export const samePair = (v: Pick<PositionValues, 'latitude' | 'longitude'>, loaded?: { latitude?: number | null; longitude?: number | null } | null): boolean =>
  !!loaded && loaded.latitude != null && loaded.longitude != null && v.latitude !== '' && v.longitude !== ''
  && round6(loaded.latitude) === round6(Number(v.latitude)) && round6(loaded.longitude) === round6(Number(v.longitude));

/**
 * What the API takes for a position: the loaded pair as loaded when the form still shows it (a box rounded to 6 decimals is not an edit, so
 * an unrelated save is not a change), what was typed or picked otherwise; nothing (with no source or accuracy) when cleared; the accuracy
 * only with a phone position.
 */
export function positionFields(v: PositionValues, loaded?: { latitude?: number | null; longitude?: number | null } | null) {
  const latitude = keep(v.latitude, loaded?.latitude);
  const longitude = keep(v.longitude, loaded?.longitude);
  if (latitude === null && longitude === null) return { latitude: null, longitude: null, positionSource: null, positionAccuracyM: null };
  return { latitude, longitude, positionSource: v.positionSource, positionAccuracyM: v.positionSource === 'Gps' ? v.positionAccuracyM : null };
}
