import { DEFAULT_THEME } from '@mantine/core';
import type { ExpressionSpecification } from 'maplibre-gl';
import type { HealthBand } from '@/api/types';
import { lineBetween, workPlace } from './chainage';

/**
 * 0.42.0: what the map draws, from the map answers' tuples (GET /api/map/assets, /work, /permits). Pure: GeoJSON and colours, no MapLibre.
 * Every point carries its colour and a rank; a cluster takes the highest rank of its members (its worst), so a cluster with an overdue job
 * or a failing asset shows red. Points the server placed from a parent asset, location or site (src above 3) are drawn hollow.
 */
const c = DEFAULT_THEME.colors;
const GREY = c.gray[6];

/** Where a map point came from (the server's MapPointSource). */
export const SRC = { spot: 1, chainage: 2, asset: 3, parentAsset: 4, location: 5, site: 6 } as const;
/** True for a point inherited from a parent asset, location or site: drawn hollow. */
export const inherited = (src: number) => src > SRC.asset;

export type ColourBy = 'status' | 'health';

/** GET /api/map/assets `points`. */
export type AssetPointRow = [id: string, number: string, lat: number, lng: number, status: string, band: HealthBand | null];
/** GET /api/map/assets `places`: a site or location square with how many assets it holds that have no point of their own. */
export type PlaceRow = [kind: 'site' | 'location', id: string, name: string, lat: number, lng: number, count: number];
/** One open job on a linear asset: a point (no `toKm`) or a segment. */
export type DefectRow = [workOrderId: string, number: string, fromKm: number, toKm: number | null];
/** GET /api/map/assets `lines`: a linear asset, its chainage range, its line (`[lat, lng]` pairs) and its open defects. */
export type LineRow = [id: string, number: string, startKm: number, endKm: number, points: [number, number][], defects: DefectRow[]];
/** GET /api/map/work `points`. */
export type WorkPointRow = [id: string, number: string, lat: number, lng: number, status: string, priority: string, dueDate: string | null, overdue: boolean, assigned: boolean, src: number];
/** GET /api/map/permits `points`. */
export type PermitPointRow = [permitId: string, number: string, workOrderId: string, lat: number, lng: number, status: string, validTo: string | null, src: number];

type PointGeometry = { type: 'Point'; coordinates: [number, number] };
type LineGeometry = { type: 'LineString'; coordinates: [number, number][] };
export type MapFeature<P> = { type: 'Feature'; geometry: PointGeometry | LineGeometry; properties: P };
export type MapFeatures<P> = { type: 'FeatureCollection'; features: MapFeature<P>[] };

const point = (lat: number, lng: number): PointGeometry => ({ type: 'Point', coordinates: [lng, lat] });
const collection = <P>(features: MapFeature<P>[]): MapFeatures<P> => ({ type: 'FeatureCollection', features });

// Ranks: 0 is "nothing to say" (grey); higher is worse. The colour lists are indexed by rank.
const ASSET_STATUS_RANK: Record<string, number> = { Active: 1, InStorage: 2, Inactive: 3, UnderRepair: 4 };
const ASSET_STATUS_COLOURS = [GREY, c.green[7], c.blue[7], GREY, c.orange[7]];
const HEALTH_RANK: Record<HealthBand, number> = { good: 1, fair: 2, poor: 3, veryPoor: 4, failing: 5 };
const HEALTH_COLOURS = [GREY, c.green[7], c.lime[7], c.yellow[7], c.orange[7], c.red[7]];
const WORK_RANK: Record<string, number> = { InProgress: 1, OnHold: 2, Open: 3 };
const WORK_OVERDUE = 4;
const PERMIT_RANK: Record<string, number> = { Issued: 1, Approved: 2, Requested: 3, Suspended: 4 };

/** Colours by rank, for a cluster: asset status or health band. */
export const assetRankColours = (by: ColourBy): string[] => (by === 'health' ? HEALTH_COLOURS : ASSET_STATUS_COLOURS);
/** Colours by rank for work: a cluster holding overdue work is red. */
export const workRankColours = [GREY, c.green[7], c.yellow[7], c.blue[7], c.red[7]];
/** Colours by rank for permits. */
export const permitRankColours = [GREY, c.green[7], c.blue[7], GREY, c.red[7]];

export function rankAsset(status: string, band: HealthBand | null, by: ColourBy): number {
  return by === 'health' ? (band ? HEALTH_RANK[band] ?? 0 : 0) : ASSET_STATUS_RANK[status] ?? 0;
}
export const rankWork = (status: string, overdue: boolean): number => (overdue ? WORK_OVERDUE : WORK_RANK[status] ?? 0);
export const rankPermit = (status: string): number => PERMIT_RANK[status] ?? 0;

export const assetColour = (status: string, band: HealthBand | null, by: ColourBy): string => assetRankColours(by)[rankAsset(status, band, by)];
/** A job's own colour is its status; an overdue job gets a red ring (and its cluster turns red), not a red fill. */
export const workColour = (status: string): string => workRankColours[WORK_RANK[status] ?? 0];
export const permitColour = (status: string): string => permitRankColours[rankPermit(status)];

/** The cluster property every clustered source keeps: the highest member rank. */
export const clusterProperties = { rank: ['max', ['get', 'rank']] };

/** A paint value colouring a point or a cluster by its `rank`. */
export const rankColour = (colours: string[]): ExpressionSpecification => ['at', ['get', 'rank'], ['literal', colours]];

export type AssetPointProps = { id: string; number: string; status: string; band: HealthBand | null; colour: string; rank: number };
export function assetFeatures(rows: AssetPointRow[], by: ColourBy): MapFeatures<AssetPointProps> {
  return collection(rows.map(([id, number, lat, lng, status, band]) => ({
    type: 'Feature', geometry: point(lat, lng),
    properties: { id, number, status, band, colour: assetColour(status, band, by), rank: rankAsset(status, band, by) },
  })));
}

export type PlaceProps = { kind: 'site' | 'location'; id: string; name: string; count: number };
export function placeFeatures(rows: PlaceRow[]): MapFeatures<PlaceProps> {
  return collection(rows.map(([kind, id, name, lat, lng, count]) => ({ type: 'Feature', geometry: point(lat, lng), properties: { kind, id, name, count } })));
}

/** A line's own feature (`kind: 'line'`, `id` the asset) or one of its defects (`kind: 'defect'`, `id` the job, `assetId` the line). */
export type LineProps = { kind: 'line' | 'defect'; id: string; number: string; assetId: string };
export function lineFeatures(rows: LineRow[]): MapFeatures<LineProps> {
  const features: MapFeature<LineProps>[] = [];
  for (const [assetId, assetNumber, startKm, endKm, points, defects] of rows) {
    features.push({ type: 'Feature', geometry: { type: 'LineString', coordinates: points.map(([lat, lng]) => [lng, lat]) }, properties: { kind: 'line', id: assetId, number: assetNumber, assetId } });
    for (const [id, number, fromKm, toKm] of defects) {
      const properties: LineProps = { kind: 'defect', id, number, assetId };
      if (toKm == null) {
        const at = workPlace(points, startKm, endKm, fromKm);
        if (at) features.push({ type: 'Feature', geometry: point(at.lat, at.lng), properties });
      } else {
        const stretch = lineBetween(points, startKm, endKm, fromKm, toKm);
        if (stretch.length >= 2) features.push({ type: 'Feature', geometry: { type: 'LineString', coordinates: stretch.map((p) => [p.lng, p.lat]) }, properties });
      }
    }
  }
  return collection(features);
}

export type WorkPointProps = {
  id: string; number: string; status: string; priority: string; dueDate: string | null; overdue: boolean; assigned: boolean;
  src: number; hollow: boolean; colour: string; rank: number;
};
export function workFeatures(rows: WorkPointRow[]): MapFeatures<WorkPointProps> {
  return collection(rows.map(([id, number, lat, lng, status, priority, dueDate, overdue, assigned, src]) => ({
    type: 'Feature', geometry: point(lat, lng),
    properties: { id, number, status, priority, dueDate, overdue, assigned, src, hollow: inherited(src), colour: workColour(status), rank: rankWork(status, overdue) },
  })));
}

export type PermitPointProps = { id: string; number: string; workOrderId: string; status: string; validTo: string | null; src: number; hollow: boolean; colour: string; rank: number };
export function permitFeatures(rows: PermitPointRow[]): MapFeatures<PermitPointProps> {
  return collection(rows.map(([id, number, workOrderId, lat, lng, status, validTo, src]) => ({
    type: 'Feature', geometry: point(lat, lng),
    properties: { id, number, workOrderId, status, validTo, src, hollow: inherited(src), colour: permitColour(status), rank: rankPermit(status) },
  })));
}
