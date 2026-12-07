import { useEffect, useMemo, useRef, useState } from 'react';
import { Center, DEFAULT_THEME, Loader, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { GeoJSONSource, Map as MapLibreMap, MapMouseEvent, MapTouchEvent } from 'maplibre-gl';
import type { LatLng } from '@/map/geo';
import type { WorkPointRow } from '@/map/layers';
import { loadMapLibre } from '@/map/load';
import { MapView, type MapSource } from '@/map/MapView';
import { roundSource, spotSource, workSource, type RoundRow } from '@/pages/map/mapSources';
import { loadFailedKey } from './techMap';

/**
 * 0.42.0 (§6): the phone's map, in its own file (loaded through MapPanel only when shown). MapLibre comes through `loadMapLibre` (its files
 * are kept on the phone the first time the map opens, not with the release), so the very first open needs a connection: offline it says so,
 * and the jobs list keeps working. The attribution is compact (the phone). Points open their job; a long press reports a problem there.
 */
export type TechMapJobPoint = { id: string; number: string; point: LatLng; src: number; status: string; priority: string; dueDate: string | null; overdue: boolean };

export type TechMapProps = {
  styleUrl: string;
  /** The phone has a connection: says which text shows when MapLibre's files can't load. */
  online: boolean;
  h?: number | string;
  jobs?: TechMapJobPoint[];
  /** A round's stops in walking order (n from 1), joined from the fix by a dotted line. */
  walk?: { id: string; point: LatLng; n: number }[];
  /** Where the technician stood when they asked: shown, never kept. */
  fix?: LatLng | null;
  /** The spot long-pressed for a report, while its sheet is open. */
  spot?: LatLng | null;
  onOpenJob?: (id: string) => void;
  onLongPress?: (at: LatLng) => void;
};

const BLUE = DEFAULT_THEME.colors.blue[7];
const WHITE = DEFAULT_THEME.white;
const LONG_PRESS_MS = 600;
const NO_JOBS: TechMapJobPoint[] = [];
const NO_STOPS: { id: string; point: LatLng; n: number }[] = [];

const lineSource = (id: string, points: LatLng[]): MapSource => ({
  id,
  data: { type: 'FeatureCollection', features: points.length < 2 ? [] : [{ type: 'Feature', geometry: { type: 'LineString', coordinates: points.map((p) => [p.lng, p.lat]) }, properties: {} }] },
  layers: [{ id: `${id}-line`, type: 'line', source: id, layout: { 'line-cap': 'round' }, paint: { 'line-color': BLUE, 'line-width': 3, 'line-dasharray': [1, 2] } }],
});

const fixSource = (at: LatLng): MapSource => ({
  id: 'fix',
  data: { type: 'FeatureCollection', features: [{ type: 'Feature', geometry: { type: 'Point', coordinates: [at.lng, at.lat] }, properties: {} }] },
  layers: [{ id: 'fix-point', type: 'circle', source: 'fix', paint: { 'circle-radius': 7, 'circle-color': BLUE, 'circle-stroke-width': 3, 'circle-stroke-color': WHITE } }],
});

export default function TechMap({ styleUrl, online, h = 360, jobs = NO_JOBS, walk = NO_STOPS, fix = null, spot = null, onOpenJob, onLongPress }: TechMapProps) {
  const { t } = useTranslation();
  const [lib, setLib] = useState<'loading' | 'ready' | 'failed'>('loading');
  const [map, setMap] = useState<MapLibreMap | null>(null);
  const handlers = useRef({ onOpenJob, onLongPress });
  useEffect(() => { handlers.current = { onOpenJob, onLongPress }; }, [onOpenJob, onLongPress]);

  // MapLibre first (from the phone's map cache, or the network): offline without a kept copy, say a connection is needed once; try
  // again when the connection comes back.
  useEffect(() => {
    if (lib !== 'loading') return;
    let gone = false;
    loadMapLibre().then(() => { if (!gone) setLib('ready'); }, () => { if (!gone) setLib('failed'); });
    return () => { gone = true; };
  }, [lib]);
  useEffect(() => { if (online && lib === 'failed') setLib('loading'); }, [online]); // eslint-disable-line react-hooks/exhaustive-deps

  // Help pictures (0.43.0): the map is marked once MapLibre has drawn it with its tiles, so a picture never shows an empty grid.
  const [drawn, setDrawn] = useState(false);
  useEffect(() => {
    if (!map) return;
    const onIdle = () => setDrawn(true);
    map.on('idle', onIdle);
    return () => { map.off('idle', onIdle); };
  }, [map]);

  const walkLine = useMemo(() => lineSource('walk', [...(fix ? [fix] : []), ...walk.map((s) => s.point)]), [fix, walk]);
  const work = useMemo(() => workSource(jobs.map((j): WorkPointRow => [j.id, j.number, j.point.lat, j.point.lng, j.status, j.priority, j.dueDate, j.overdue, true, j.src])), [jobs]);
  const stops = useMemo(() => roundSource(walk.map((s): RoundRow => ['', s.id, s.n, s.point.lat, s.point.lng])), [walk]);
  const here = useMemo(() => (fix ? fixSource(fix) : null), [fix]);
  const marked = useMemo(() => (spot ? spotSource(spot) : null), [spot]);
  const sources = useMemo(() => [walkLine, work, stops, ...(here ? [here] : []), ...(marked ? [marked] : [])], [walkLine, work, stops, here, marked]);

  // Fit the points once per set shown (a job, a round, a chip), with the fix.
  const fitted = useRef('');
  useEffect(() => {
    if (!map) return;
    const points = [...jobs.map((j) => j.point), ...walk.map((s) => s.point), ...(fix ? [fix] : [])];
    const key = [...jobs.map((j) => j.id), ...walk.map((s) => s.id), fix ? 'fix' : ''].join(',');
    if (points.length === 0 || fitted.current === key) return;
    fitted.current = key;
    const lats = points.map((p) => p.lat);
    const lngs = points.map((p) => p.lng);
    const [south, north, west, east] = [Math.min(...lats), Math.max(...lats), Math.min(...lngs), Math.max(...lngs)];
    if (south === north && west === east) map.jumpTo({ center: [west, south], zoom: 16 });
    else map.fitBounds([[west, south], [east, north]], { padding: 40, maxZoom: 16, duration: 0 });
  }, [map, jobs, walk, fix]);

  // A tap on a job opens it, on a cluster zooms in; a long press (or a right click) reports a problem at the spot.
  useEffect(() => {
    if (!map) return;
    const ll = (e: { lngLat: { lat: number; lng: number } }): LatLng => ({ lat: e.lngLat.lat, lng: e.lngLat.lng });
    const onClick = (e: MapMouseEvent) => {
      const layers = ['work-clusters', 'work-points'].filter((id) => map.getLayer(id));
      const f = layers.length > 0 ? map.queryRenderedFeatures(e.point, { layers })[0] : undefined;
      if (!f) return;
      const p = (f.properties ?? {}) as Record<string, unknown>;
      if (p.cluster) {
        const at = (f.geometry as { coordinates: [number, number] }).coordinates;
        map.getSource<GeoJSONSource>('work')?.getClusterExpansionZoom(Number(p.cluster_id)).then((zoom) => map.easeTo({ center: at, zoom }), () => {});
        return;
      }
      if (typeof p.id === 'string') handlers.current.onOpenJob?.(p.id);
    };
    const onContext = (e: MapMouseEvent) => {
      if (!handlers.current.onLongPress) return;
      e.preventDefault();
      handlers.current.onLongPress(ll(e));
    };
    let press: ReturnType<typeof setTimeout> | undefined;
    const onTouchStart = (e: MapTouchEvent) => {
      clearTimeout(press);
      if (!handlers.current.onLongPress || e.points.length !== 1) return;
      const at = ll(e);
      press = setTimeout(() => handlers.current.onLongPress?.(at), LONG_PRESS_MS);
    };
    const cancelPress = () => clearTimeout(press);
    map.on('click', onClick);
    map.on('contextmenu', onContext);
    map.on('touchstart', onTouchStart);
    map.on('touchmove', cancelPress);
    map.on('touchend', cancelPress);
    map.on('touchcancel', cancelPress);
    return () => {
      clearTimeout(press);
      map.off('click', onClick);
      map.off('contextmenu', onContext);
      map.off('touchstart', onTouchStart);
      map.off('touchmove', cancelPress);
      map.off('touchend', cancelPress);
      map.off('touchcancel', cancelPress);
    };
  }, [map]);

  if (lib === 'loading') return <Center h={h}><Loader size="sm" /></Center>;
  if (lib === 'failed') return <Center h={h} p="md"><Text c="dimmed" fz="sm" ta="center">{t(loadFailedKey(online))}</Text></Center>;
  return <div {...(drawn ? { 'data-help': 'tech.map.drawn' } : {})}><MapView styleUrl={styleUrl} sources={sources} compact h={h} onMap={setMap} /></div>;
}
