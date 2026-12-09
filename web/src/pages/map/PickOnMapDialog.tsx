import { useEffect, useMemo, useRef, useState } from 'react';
import { Button, Group, Modal, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import type { Map as MapLibreMap, MapMouseEvent, Marker } from 'maplibre-gl';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { Site } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { fmtNumber } from '@/components/utils';
import { isPosition, type LatLng } from '@/map/geo';
import { addPoint, MAX_LINE_POINTS, movePoint, roundPosition, undoPoint, type LinePoint } from '@/map/linePoints';
import { loadMapLibre } from '@/map/load';
import { MapView, type MapSource } from '@/map/MapView';

/**
 * 0.42.0 (§2, §7): "Pick on map" and "Draw the line". In `point` mode a draggable pin (a click moves it) starting at the current or
 * inherited point, else the site, else the organization's sites in view; `onPick` gives `{ lat, lng, source: 'Map' }`. In `line` mode a click
 * adds a point, a drag moves one, Undo and Clear, at most 1,000; `onPick` gives the `[lat, lng]` points. This is a lazy chunk: the forms open
 * it with `lazy(() => import(...))`, so MapLibre stays out of them until someone picks.
 */
export type PickResult = { lat: number; lng: number; source: 'Map' } | LinePoint[];

export type PickOnMapDialogProps = {
  opened: boolean;
  onClose: () => void;
  /** The current or inherited point to start from (null: the site, then the organization's sites). */
  start: LatLng | null;
  mode: 'point' | 'line';
  /** The line so far (line mode). */
  points?: LinePoint[];
  onPick: (result: PickResult) => void;
  /** The record's site, for the first view when there is no point yet. */
  siteId?: string | null;
};

const BLUE = '#1c7ed6';
const HEIGHT = 420;

export default function PickOnMapDialog(props: PickOnMapDialogProps) {
  const { t } = useTranslation();
  return (
    <Modal opened={props.opened} onClose={props.onClose} size="xl" title={props.mode === 'line' ? t('map.drawLine') : t('map.pickOnMap')}>
      <Picker {...props} />
    </Modal>
  );
}

function Picker({ onClose, start, mode, points, onPick, siteId }: PickOnMapDialogProps) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const [map, setMap] = useState<MapLibreMap | null>(null);
  const [pin, setPin] = useState<LatLng | null>(start);
  const [pts, setPts] = useState<LinePoint[]>(points ?? []);
  const markers = useRef<Marker[]>([]);
  const [libFailed, setLibFailed] = useState(false);
  const placed = useRef(false);
  const needSites = mode === 'point' ? !start : !(points && points.length > 0) && !start;
  const sites = useQuery({ queryKey: ['sites', 'map-start'], queryFn: () => get<Site[]>('/sites'), enabled: needSites, retry: false, staleTime: 60_000 });
  const siteReady = !needSites || sites.isSuccess || sites.isError;

  // The first view, once: the points we have, else the site, else every site that has a position; the pin starts at the site (point mode).
  useEffect(() => {
    if (!map || placed.current || !siteReady) return;
    placed.current = true;
    const fit = (list: LatLng[], zoom: number) => {
      if (list.length === 0) return;
      const lats = list.map((p) => p.lat);
      const lngs = list.map((p) => p.lng);
      const [south, north, west, east] = [Math.min(...lats), Math.max(...lats), Math.min(...lngs), Math.max(...lngs)];
      if (south === north && west === east) map.jumpTo({ center: [west, south], zoom });
      else map.fitBounds([[west, south], [east, north]], { padding: 48, maxZoom: zoom, duration: 0 });
    };
    if (mode === 'line' && pts.length > 0) { fit(pts.map(([lat, lng]) => ({ lat, lng })), 16); return; }
    if (start) { map.jumpTo({ center: [start.lng, start.lat], zoom: 16 }); return; }
    const placedSites = (sites.data ?? []).filter((s) => isPosition(s.latitude, s.longitude)).map((s) => ({ id: s.id, lat: s.latitude!, lng: s.longitude! }));
    const own = placedSites.find((s) => s.id === siteId);
    if (own) {
      if (mode === 'point') setPin({ lat: own.lat, lng: own.lng });
      map.jumpTo({ center: [own.lng, own.lat], zoom: 15 });
    } else fit(placedSites, 12);
  }, [map, siteReady]); // eslint-disable-line react-hooks/exhaustive-deps

  // A click: moves the pin, or adds a point to the line.
  useEffect(() => {
    if (!map) return;
    const onClick = (e: MapMouseEvent) => {
      const p = { lat: e.lngLat.lat, lng: e.lngLat.lng };
      if (mode === 'point') setPin(roundPosition(p)); else setPts((cur) => addPoint(cur, p));
    };
    map.on('click', onClick);
    map.getCanvas().style.cursor = 'crosshair';
    return () => { map.off('click', onClick); };
  }, [map, mode]);

  // The markers follow the pin or the points: one draggable marker each, reconciled by position in the list.
  useEffect(() => {
    if (!map) return;
    let off = false;
    loadMapLibre().then((lib) => {
      if (off) return;
      const want: LatLng[] = mode === 'point' ? (pin ? [pin] : []) : pts.map(([lat, lng]) => ({ lat, lng }));
      const list = markers.current;
      while (list.length > want.length) list.pop()!.remove();
      want.forEach((p, i) => {
        let m = list[i];
        if (!m) {
          m = new lib.Marker({ draggable: true, color: BLUE }).setLngLat([p.lng, p.lat]).addTo(map);
          const marker = m;
          const at = () => ({ lat: marker.getLngLat().lat, lng: marker.getLngLat().lng });
          if (mode === 'point') marker.on('dragend', () => setPin(roundPosition(at())));
          else marker.on('drag', () => setPts((cur) => movePoint(cur, i, at())));
          list.push(m);
        } else m.setLngLat([p.lng, p.lat]);
      });
    }).catch((error: unknown) => {
      // The markers' MapLibre didn't load (final review M-q): say so, the way the map itself does, instead of an unhandled rejection.
      if (off) return;
      console.error('MapLibre did not load:', error);
      setLibFailed(true);
    });
    return () => { off = true; };
  }, [map, mode, pin, pts]);
  useEffect(() => () => { markers.current.forEach((m) => m.remove()); markers.current = []; }, []);

  const sources = useMemo<MapSource[]>(() => (mode === 'line' ? [{
    id: 'draft',
    data: { type: 'FeatureCollection', features: pts.length >= 2 ? [{ type: 'Feature', geometry: { type: 'LineString', coordinates: pts.map(([lat, lng]) => [lng, lat]) }, properties: {} }] : [] },
    layers: [{ id: 'draft-line', type: 'line', source: 'draft', paint: { 'line-color': BLUE, 'line-width': 4 } }],
  }] : []), [mode, pts]);

  const done = () => {
    if (mode === 'point') { if (pin) onPick({ ...roundPosition(pin), source: 'Map' }); } else onPick(pts);
    onClose();
  };

  return (
    <Stack gap="sm">
      <Text fz="sm" c="dimmed">{mode === 'line' ? t('map.lineHint') : t('map.pinHint')}</Text>
      <MapView helpProps={{ 'data-help': 'map.pick.canvas' }} styleUrl={me?.maps?.styleUrl ?? null} sources={sources} onMap={setMap} h={HEIGHT} />
      {libFailed && <Text fz="xs" c="red" role="alert">{t('map.loadFailed')}</Text>}
      <Group justify="space-between">
        {mode === 'line' ? (
          <Group gap="xs">
            <Button size="xs" variant="default" disabled={pts.length === 0} onClick={() => setPts(undoPoint)}>{t('map.undo')}</Button>
            <Button size="xs" variant="default" disabled={pts.length === 0} onClick={() => setPts([])}>{t('common.clear')}</Button>
            <Text fz="xs" c="dimmed">{t('map.pointCount', { n: pts.length, max: fmtNumber(MAX_LINE_POINTS) })}</Text>
          </Group>
        ) : <span />}
        <Group gap="xs">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button data-help="map.pick.save" disabled={mode === 'point' ? !pin : pts.length < 2} onClick={done}>{mode === 'line' ? t('map.useLine') : t('map.usePosition')}</Button>
        </Group>
      </Group>
    </Stack>
  );
}
