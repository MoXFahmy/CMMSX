import { useEffect, useRef, useState } from 'react';
import { Button, Center, DEFAULT_THEME, Group, Paper, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { ControlPosition, ErrorEvent, ExpressionSpecification, GeoJSONSource, GeoJSONSourceSpecification, LayerSpecification, Map as MapLibreMap } from 'maplibre-gl';
import { blankStyle, MAP_FONT } from './blankStyle';
import { createFallback, STYLE_WAIT_MS } from './fallback';
import { clusterProperties, rankColour } from './layers';
import { loadMapLibre } from './load';

/**
 * 0.42.0: the map itself, thin: MapLibre loads on demand (never on the server or in tests, where effects don't run). It shows the server's
 * style, or the built-in blank one when there is none, and switches to the blank one with a banner and Try again when the background
 * can't load (fallback.ts), so points, lines and the list keep working with no tiles. GeoJSON sources are added again after each style.
 */

/** A GeoJSON source on the map (from layers.ts), clustered by rank when `cluster` is given, with its layers (default: pointLayers). */
export type MapSource = {
  id: string;
  data: GeoJSONSourceSpecification['data'];
  cluster?: { rankColours: string[] };
  layers?: LayerSpecification[];
};

export type MapViewProps = {
  /** The server's map style; null shows the built-in blank style (no banner: there is nothing to fall back from). */
  styleUrl: string | null;
  sources?: MapSource[];
  /** The phone: attribution folded into its (i) button. The web shows it expanded. */
  compact?: boolean;
  /** The height (default: fill the parent). */
  h?: number | string;
  /** The help anchor of the map box, passed by the screen as an object with one data-help key (0.44.0). */
  helpProps?: { 'data-help'?: string };
  /** The map once created (null when it goes), for fitting, events and drawing. */
  onMap?: (map: MapLibreMap | null) => void;
  /** Told when the map switches to the blank style (true, with Try again) and back on Try again (false). */
  onFallback?: (blank: boolean, retry: () => void) => void;
  /** Shows the fallback banner over the map (default); false when the page shows it itself (from `onFallback`). */
  banner?: boolean;
};

/** Where the zoom buttons go: the inline end of the text, the far side from a panel at its start (top left in Arabic; review of Task 12). */
export const controlCorner = (dir: 'ltr' | 'rtl'): ControlPosition => (dir === 'rtl' ? 'top-left' : 'top-right');

const CLUSTER = { cluster: true, clusterRadius: 50, clusterMaxZoom: 16, clusterProperties } as const;
const NO_SOURCES: MapSource[] = [];
/** Cairo, the whole of Egypt in view: where a map starts until its page fits it to its points. */
const START = { center: [31.2357, 30.0444] as [number, number], zoom: 5 };
const WHITE = DEFAULT_THEME.white;
const GREY = DEFAULT_THEME.colors.gray[6];

/**
 * The default layers of a source: clusters coloured by their worst member with their count, then the points (by their `colour`; hollow
 * when inherited from a parent, location or site) and any lines.
 */
export function pointLayers(id: string, rankColours?: string[]): LayerSpecification[] {
  const hollow: ExpressionSpecification = ['boolean', ['get', 'hollow'], false];
  const colour: ExpressionSpecification = ['coalesce', ['get', 'colour'], GREY];
  const layers: LayerSpecification[] = [];
  if (rankColours) {
    layers.push({
      id: `${id}-clusters`, type: 'circle', source: id, filter: ['has', 'point_count'],
      paint: { 'circle-color': rankColour(rankColours), 'circle-radius': ['step', ['get', 'point_count'], 14, 25, 18, 100, 22], 'circle-stroke-width': 2, 'circle-stroke-color': WHITE },
    });
    layers.push({
      id: `${id}-count`, type: 'symbol', source: id, filter: ['has', 'point_count'],
      layout: { 'text-field': ['get', 'point_count_abbreviated'], 'text-font': MAP_FONT, 'text-size': 12, 'text-allow-overlap': true },
      paint: { 'text-color': WHITE },
    });
  }
  layers.push({
    id: `${id}-lines`, type: 'line', source: id, filter: ['==', ['geometry-type'], 'LineString'],
    paint: { 'line-color': colour, 'line-width': 4 },
  });
  layers.push({
    id: `${id}-points`, type: 'circle', source: id, filter: ['all', ['!', ['has', 'point_count']], ['==', ['geometry-type'], 'Point']],
    paint: {
      'circle-radius': 7,
      'circle-color': ['case', hollow, WHITE, colour],
      'circle-stroke-width': ['case', hollow, 3, 1.5],
      'circle-stroke-color': ['case', hollow, colour, WHITE],
    },
  });
  return layers;
}

/** The map background couldn't load: the banner over the blank style, with Try again (C24). Its inline end leaves room for the zoom buttons. */
export function FallbackBanner({ onRetry }: { onRetry: () => void }) {
  const { t } = useTranslation();
  return (
    <Paper withBorder shadow="sm" p="xs" role="status" style={{ position: 'absolute', top: 8, insetInlineStart: 8, insetInlineEnd: 56, zIndex: 2 }}>
      <Group justify="space-between" gap="xs" wrap="nowrap">
        <Text fz="sm">{t('map.backgroundFailed')}</Text>
        <Button size="compact-sm" variant="light" onClick={onRetry}>{t('map.tryAgain')}</Button>
      </Group>
    </Paper>
  );
}

export function MapView({ styleUrl, sources = NO_SOURCES, compact = false, h = '100%', onMap, onFallback, banner = true, helpProps }: MapViewProps) {
  const { t, i18n } = useTranslation();
  const box = useRef<HTMLDivElement>(null);
  const mapRef = useRef<MapLibreMap | null>(null);
  /** True between a style's load and the next style change: sources can be added. */
  const readyRef = useRef(false);
  /** The sources on the map now, with their layer ids (so a source left out of `sources` is taken off) and the data last set. */
  const addedRef = useRef(new Map<string, { layers: string[]; data: MapSource['data'] }>());
  const sourcesRef = useRef(sources);
  const onMapRef = useRef(onMap);
  const onFallbackRef = useRef(onFallback);
  const retryRef = useRef<() => void>(() => {});
  const [blank, setBlank] = useState(false);
  const [failed, setFailed] = useState(false);

  useEffect(() => { onMapRef.current = onMap; onFallbackRef.current = onFallback; }, [onMap, onFallback]);

  /**
   * Puts `list` on the map: new sources with their layers, new data for the ones there (only when it is another object: a page keeps a
   * source's data the same object while it has not changed, so drawing an area does not re-send thousands of points), and takes off the
   * ones no longer listed.
   */
  const sync = (map: MapLibreMap, list: MapSource[]) => {
    const added = addedRef.current;
    for (const [id, { layers: layerIds }] of added) {
      if (list.some((s) => s.id === id)) continue;
      for (const layerId of layerIds) if (map.getLayer(layerId)) map.removeLayer(layerId);
      if (map.getSource(id)) map.removeSource(id);
      added.delete(id);
    }
    for (const s of list) {
      const on = added.get(s.id);
      if (on) {
        if (on.data !== s.data) { map.getSource<GeoJSONSource>(s.id)?.setData(s.data); on.data = s.data; }
        continue;
      }
      map.addSource(s.id, { type: 'geojson', data: s.data, ...(s.cluster ? CLUSTER : {}) });
      const layers = s.layers ?? pointLayers(s.id, s.cluster?.rankColours);
      for (const layer of layers) map.addLayer(layer);
      added.set(s.id, { layers: layers.map((l) => l.id), data: s.data });
    }
  };

  useEffect(() => {
    sourcesRef.current = sources;
    const map = mapRef.current;
    if (map && readyRef.current) sync(map, sources);
  }, [sources]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    const container = box.current;
    if (!container) return;
    let cancelled = false;
    let map: MapLibreMap | null = null;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let shownBlank = false;
    const fallback = createFallback(Date.now);
    const ours = (id?: string) => !!id && addedRef.current.has(id);
    const setStyle = (style: Parameters<MapLibreMap['setStyle']>[0]) => {
      readyRef.current = false;
      addedRef.current.clear();
      map!.setStyle(style, { diff: false });
    };
    const check = () => {
      if (!map || shownBlank || !fallback.blank) return;
      shownBlank = true;
      clearTimeout(timer);
      setStyle(blankStyle());
      setBlank(true);
      onFallbackRef.current?.(true, () => retryRef.current());
    };
    const wait = () => {
      clearTimeout(timer);
      timer = setTimeout(() => { fallback.tick(); check(); }, STYLE_WAIT_MS);
    };
    retryRef.current = () => {
      if (!map || !styleUrl) return;
      fallback.retry();
      shownBlank = false;
      setBlank(false);
      onFallbackRef.current?.(false, () => retryRef.current());
      setStyle(styleUrl);
      wait();
    };

    loadMapLibre().then((lib) => {
      if (cancelled) return;
      map = new lib.Map({
        container,
        style: styleUrl ?? blankStyle(),
        ...START,
        attributionControl: { compact },
        locale: {
          'Map.Title': t('map.title'),
          'NavigationControl.ZoomIn': t('map.zoomIn'),
          'NavigationControl.ZoomOut': t('map.zoomOut'),
          'AttributionControl.ToggleAttribution': t('map.credits'),
        },
      });
      map.addControl(new lib.NavigationControl({ showCompass: false }), controlCorner(i18n.dir()));
      map.on('style.load', () => {
        fallback.styleLoaded();
        readyRef.current = true;
        sync(map!, sourcesRef.current);
      });
      if (styleUrl) {
        map.on('error', (e: ErrorEvent & { sourceId?: string; tile?: unknown }) => {
          if (ours(e.sourceId)) { console.error(e.error); return; }
          console.warn('map background:', e.error?.message);
          if (e.tile || e.sourceId) fallback.tileError(); else fallback.styleError();
          check();
        });
        map.on('sourcedata', (e) => { if (e.tile && !ours(e.sourceId)) fallback.tileLoaded(); });
        wait();
      }
      mapRef.current = map;
      onMapRef.current?.(map);
    }, (error: unknown) => {
      if (cancelled) return;
      console.error('MapLibre did not load:', error);
      setFailed(true);
    });

    return () => {
      cancelled = true;
      clearTimeout(timer);
      retryRef.current = () => {};
      readyRef.current = false;
      addedRef.current.clear();
      if (map) { onMapRef.current?.(null); map.remove(); }
      mapRef.current = null;
      setBlank(false);
      setFailed(false);
    };
  }, [styleUrl, compact, t, i18n]);

  return (
    <div data-map-view="" {...helpProps} style={{ position: 'relative', width: '100%', height: h }}>
      <div ref={box} style={{ width: '100%', height: '100%' }} />
      {failed && <Center pos="absolute" inset={0}><Text c="dimmed" fz="sm">{t('map.loadFailed')}</Text></Center>}
      {banner && blank && styleUrl && <FallbackBanner onRetry={() => retryRef.current()} />}
    </div>
  );
}
