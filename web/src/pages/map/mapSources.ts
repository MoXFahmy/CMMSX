import { DEFAULT_THEME } from '@mantine/core';
import type { LayerSpecification } from 'maplibre-gl';
import { MAP_FONT } from '@/map/blankStyle';
import type { LatLng } from '@/map/geo';
import {
  assetFeatures, assetRankColours, lineFeatures, permitFeatures, permitRankColours, placeFeatures, workFeatures, workRankColours,
  type AssetPointRow, type ColourBy, type LineRow, type PermitPointRow, type PlaceRow, type WorkPointRow,
} from '@/map/layers';
import { pointLayers, type MapSource } from '@/map/MapView';
import type { Shape } from '@/map/select';

/**
 * 0.42.0 (§3, §4): the sources the Map page hands to MapView, pure. MapView adds a source's layers and cluster colours once, when its id is
 * new (review of Task 12), so each colour mode of the assets has its own id: switching Status and Health swaps the source, never reuses it.
 */
const c = DEFAULT_THEME.colors;
const RED = c.red[7];
const BLUE = c.blue[7];
const WHITE = DEFAULT_THEME.white;
const DARK = c.dark[6];

/** The image the squares are drawn with (added to the map when a style asks for it). */
export const SQUARE_IMAGE = 'cmx-square';

/** A round's stops on the work layer (GET /api/map/work `rounds`). */
export type RoundRow = [workOrderId: string, assetId: string, sequence: number, lat: number, lng: number];

export const assetSource = (rows: AssetPointRow[], by: ColourBy): MapSource =>
  ({ id: `assets-${by}`, data: assetFeatures(rows, by), cluster: { rankColours: assetRankColours(by) } });

/** Work clustered by rank (a cluster with overdue work is red), and a red ring round each overdue job. */
export function workSource(rows: WorkPointRow[]): MapSource {
  const overdue: LayerSpecification = {
    id: 'work-overdue', type: 'circle', source: 'work', filter: ['all', ['!', ['has', 'point_count']], ['==', ['get', 'overdue'], true]],
    paint: { 'circle-radius': 11, 'circle-opacity': 0, 'circle-stroke-width': 2.5, 'circle-stroke-color': RED },
  };
  return { id: 'work', data: workFeatures(rows), cluster: { rankColours: workRankColours }, layers: [...pointLayers('work', workRankColours), overdue] };
}

export const permitSource = (rows: PermitPointRow[]): MapSource =>
  ({ id: 'permits', data: permitFeatures(rows), cluster: { rankColours: permitRankColours } });

/** Sites and locations as squares with the count of their assets that have no point of their own (the name is in the popup). */
export function placeLayers(id: string): LayerSpecification[] {
  return [{
    id: `${id}-squares`, type: 'symbol', source: id,
    layout: {
      'icon-image': SQUARE_IMAGE, 'icon-text-fit': 'both', 'icon-text-fit-padding': [3, 5, 3, 5], 'icon-allow-overlap': true,
      'text-field': ['to-string', ['get', 'count']], 'text-font': MAP_FONT, 'text-size': 12, 'text-allow-overlap': true,
    },
    paint: { 'text-color': DARK },
  }];
}

export const placeSource = (rows: PlaceRow[]): MapSource => ({ id: 'places', data: placeFeatures(rows), layers: placeLayers('places') });

/** The square: 16 px, white inside a 2 px dark edge, stretched round its count (`stretch` and `content` for MapLibre's addImage). */
export function squareImage(): { width: number; height: number; data: Uint8Array; stretch: [number, number][]; content: [number, number, number, number] } {
  const size = 16;
  const edge = [0x25, 0x26, 0x2b, 255];
  const data = new Uint8Array(size * size * 4);
  for (let y = 0; y < size; y++)
    for (let x = 0; x < size; x++) {
      const px = x < 2 || y < 2 || x >= size - 2 || y >= size - 2 ? edge : [255, 255, 255, 255];
      data.set(px, (y * size + x) * 4);
    }
  return { width: size, height: size, data, stretch: [[3, 13]], content: [3, 3, 13, 13] };
}

/** Linear assets 4 px; an open defect at a point is a red marker, over a stretch an 8 px red line. */
export function lineLayers(id: string): LayerSpecification[] {
  return [
    { id: `${id}-line`, type: 'line', source: id, filter: ['==', ['get', 'kind'], 'line'], paint: { 'line-color': BLUE, 'line-width': 4 } },
    {
      id: `${id}-defect-segment`, type: 'line', source: id, filter: ['all', ['==', ['get', 'kind'], 'defect'], ['==', ['geometry-type'], 'LineString']],
      paint: { 'line-color': RED, 'line-width': 8 },
    },
    {
      id: `${id}-defect-point`, type: 'circle', source: id, filter: ['all', ['==', ['get', 'kind'], 'defect'], ['==', ['geometry-type'], 'Point']],
      paint: { 'circle-radius': 7, 'circle-color': RED, 'circle-stroke-width': 1.5, 'circle-stroke-color': WHITE },
    },
  ];
}

export const lineSource = (rows: LineRow[]): MapSource => ({ id: 'lines', data: lineFeatures(rows), layers: lineLayers('lines') });

/** The stops of the rounds on the work layer, numbered in their order. */
export function roundSource(rows: RoundRow[]): MapSource {
  return {
    id: 'rounds',
    data: {
      type: 'FeatureCollection',
      features: rows.map(([workOrderId, assetId, sequence, lat, lng]) => ({
        type: 'Feature', geometry: { type: 'Point', coordinates: [lng, lat] }, properties: { workOrderId, assetId, sequence },
      })),
    } as MapSource['data'],
    layers: [
      { id: 'rounds-stops', type: 'circle', source: 'rounds', paint: { 'circle-radius': 9, 'circle-color': WHITE, 'circle-stroke-width': 2, 'circle-stroke-color': BLUE } },
      {
        id: 'rounds-numbers', type: 'symbol', source: 'rounds',
        layout: { 'text-field': ['to-string', ['get', 'sequence']], 'text-font': MAP_FONT, 'text-size': 11, 'text-allow-overlap': true },
        paint: { 'text-color': BLUE },
      },
    ],
  };
}

/** The spot tapped for a report, while its sheet is open. */
export function spotSource(at: LatLng): MapSource {
  return {
    id: 'spot',
    data: { type: 'FeatureCollection', features: [{ type: 'Feature', geometry: { type: 'Point', coordinates: [at.lng, at.lat] }, properties: {} }] },
    layers: [{ id: 'spot-point', type: 'circle', source: 'spot', paint: { 'circle-radius': 8, 'circle-color': RED, 'circle-stroke-width': 3, 'circle-stroke-color': WHITE } }],
  };
}

const ring = (corners: LatLng[]) => [...corners, corners[0]].map((p) => [p.lng, p.lat]);

/** The area being selected: the finished shape (closed), or the corners clicked so far with the line joining them. */
export function selectionSource(shape: Shape | null, draft: LatLng[]): MapSource {
  const features: unknown[] = [];
  if (shape) {
    const corners = shape.kind === 'rectangle'
      ? [shape.a, { lat: shape.a.lat, lng: shape.b.lng }, shape.b, { lat: shape.b.lat, lng: shape.a.lng }]
      : shape.corners;
    features.push({ type: 'Feature', geometry: { type: 'Polygon', coordinates: [ring(corners)] }, properties: {} });
  }
  if (draft.length > 1) features.push({ type: 'Feature', geometry: { type: 'LineString', coordinates: draft.map((p) => [p.lng, p.lat]) }, properties: {} });
  for (const p of draft) features.push({ type: 'Feature', geometry: { type: 'Point', coordinates: [p.lng, p.lat] }, properties: {} });
  return {
    id: 'selection',
    data: { type: 'FeatureCollection', features } as MapSource['data'],
    layers: [
      { id: 'selection-fill', type: 'fill', source: 'selection', filter: ['==', ['geometry-type'], 'Polygon'], paint: { 'fill-color': BLUE, 'fill-opacity': 0.12 } },
      { id: 'selection-edge', type: 'line', source: 'selection', filter: ['!=', ['geometry-type'], 'Point'], paint: { 'line-color': BLUE, 'line-width': 2, 'line-dasharray': [2, 1] } },
      { id: 'selection-corners', type: 'circle', source: 'selection', filter: ['==', ['geometry-type'], 'Point'], paint: { 'circle-radius': 4, 'circle-color': BLUE } },
    ],
  };
}
