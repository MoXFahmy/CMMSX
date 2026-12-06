import type { PositionSource } from '@/api/types';
import { positionFields } from '@/map/position';
import { toIsoDate } from '@/components/utils';

/** What the asset body is built from (the form's values include these among their own). */
export type AssetBodyValues = {
  assetNumber: string; commissionedOn: Date | null; disposedOn: Date | null; warrantyExpiresOn: Date | null;
  purchasePrice: number | ''; currentValue: number | ''; salvageValue: number | ''; expectedLifeYears: number | ''; downtimeCostPerHour: number | '';
  runsHoursPerDay: number | ''; endOfLifeOn: Date | null;
  /** 0.42.0: the position (the pair, how it was set, a phone's accuracy), and a linear asset's chainage and line (`[lat, lng]` pairs). */
  latitude: number | ''; longitude: number | ''; positionSource: PositionSource | null; positionAccuracyM: number | null;
  startChainageKm: number | ''; endChainageKm: number | ''; linePoints: [number, number][] | null;
};

const num = (v: number | '') => (v === '' ? null : v);

/**
 * What the asset form sends. With maps on (and not for a unit, whose place is locked) the body says it manages the position and the
 * linear part (D5): the loaded pair goes back as loaded while the form still shows it, and the line goes back every time (a body that
 * manages the linear part sends the line; left out means no line), cleared with the chainage. With maps off none of those keys is sent.
 */
export function assetBody<V extends AssetBodyValues>(v: V, o: { maps: boolean; isUnit: boolean; loaded?: { latitude?: number | null; longitude?: number | null; rowVersion?: string } | null }) {
  const {
    latitude: _lat, longitude: _lng, positionSource: _source, positionAccuracyM: _accuracy, startChainageKm, endChainageKm, linePoints: _line, ...rest
  } = v;
  const mapped = o.maps && !o.isUnit;
  const linear = num(startChainageKm) !== null && num(endChainageKm) !== null;
  return {
    ...rest, commissionedOn: toIsoDate(v.commissionedOn), disposedOn: toIsoDate(v.disposedOn), warrantyExpiresOn: toIsoDate(v.warrantyExpiresOn),
    purchasePrice: num(v.purchasePrice), currentValue: num(v.currentValue), salvageValue: num(v.salvageValue), expectedLifeYears: num(v.expectedLifeYears),
    downtimeCostPerHour: num(v.downtimeCostPerHour), assetNumber: v.assetNumber || null, rowVersion: o.loaded?.rowVersion, managesCostCentre: true, managesBrand: true,
    runsHoursPerDay: v.runsHoursPerDay === '' ? null : v.runsHoursPerDay, managesRunsHoursPerDay: true, // empty = all day (24)
    endOfLifeOn: toIsoDate(v.endOfLifeOn), managesEndOfLife: o.isUnit ? true : undefined,
    ...(mapped ? {
      managesPosition: true, ...positionFields(v, o.loaded),
      managesLinear: true, startChainageKm: num(startChainageKm), endChainageKm: num(endChainageKm), linePoints: linear ? v.linePoints : null,
    } : {}),
  };
}
