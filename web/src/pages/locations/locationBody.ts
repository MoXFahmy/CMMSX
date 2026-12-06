import type { PositionSource } from '@/api/types';
import { positionFields } from '@/map/position';

/** The location form's values. The position's source and accuracy are kept with the pair, so what was loaded is sent back as it was. */
export type LocationValues = {
  siteId: string | null; parentId: string | null; code: string; name: string; type: string | null; criticality: string | null; description: string;
  notesToTechnician: string; nameAr: string; notesToTechnicianAr: string; latitude: number | ''; longitude: number | ''; isActive: boolean; costCentreId: string | null;
  positionSource: PositionSource | null; positionAccuracyM: number | null;
};

/**
 * What the form sends. The pair is always sent (as before); the loaded numbers go back untouched while the form still shows them (a box
 * rounds to 6 decimals, which is not an edit). With maps on the form also says it manages the position, with its source and accuracy
 * (D5): older pages and API clients, and maps off, change nothing of that.
 */
export function locationBody(v: LocationValues, o: { maps: boolean; loaded?: { latitude?: number | null; longitude?: number | null } | null; rowVersion?: string }) {
  const { positionSource: _source, positionAccuracyM: _accuracy, latitude: _lat, longitude: _lng, ...rest } = v;
  const { latitude, longitude, positionSource, positionAccuracyM } = positionFields(v, o.loaded);
  return {
    ...rest, latitude, longitude, managesCostCentre: true, rowVersion: o.rowVersion,
    ...(o.maps ? { managesPosition: true, positionSource, positionAccuracyM } : {}),
  };
}
