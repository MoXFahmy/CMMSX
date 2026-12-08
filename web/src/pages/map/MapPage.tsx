import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  Anchor, Badge, Box, Button, CloseButton, Flex, Group, Loader, MultiSelect, Paper, ScrollArea, SegmentedControl, Select, Stack, Switch, Tabs, Text, UnstyledButton,
} from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import type { GeoJSONSource, Map as MapLibreMap, MapMouseEvent, MapTouchEvent } from 'maplibre-gl';
import { get } from '@/api/client';
import type { AssetDetail, AssetListItem, HealthBand, LocationDetail, Lookup, MapPosition, Paged, PermitDetail, PermitStatus } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { pick } from '@/components/bilingual';
import { useEmployees } from '@/components/EmployeePicker';
import { listItems } from '@/components/listLabels';
import { PageHeader } from '@/components/PageHeader';
import { getSite } from '@/components/siteSwitch';
import { teamOptions, useTeams } from '@/components/teams';
import { fmtDate, fmtNumber } from '@/components/utils';
import { useOrgTime } from '@/components/zoned';
import type { LatLng } from '@/map/geo';
import { assetColour, permitColour, workColour, type ColourBy } from '@/map/layers';
import { mapsOn } from '@/map/mapsOn';
import { FallbackBanner, MapView, type MapSource } from '@/map/MapView';
import { MAX_CORNERS, selectInShape, type Shape } from '@/map/select';
import { shownStatus } from '@/pages/permits/permits';
import { RequestFormModal } from '@/pages/work/WorkRequestsPage';
import { AreaGive, type AreaJob } from './AreaGive';
import { useMapAssets, useMapPermits, useMapWork } from './mapData';
import {
  assetRows, dayIn, focusFrom, focusJobMissing, inView, notOnMapLink, permitEndsIn, permitRows, truncatedCap, viewBounds, workRows,
  type AssetRow, type Bounds, type Due, type Layer, type PermitRow, type WorkFilters, type WorkRow,
} from './mapList';
import { assetSource, lineSource, permitSource, placeSource, roundSource, selectionSource, spotSource, SQUARE_IMAGE, squareImage, workSource } from './mapSources';
import { ReportHere, type ReportChoice } from './ReportHere';

/**
 * 0.42.0 (§3–§5): the Map page, loaded on demand (App.tsx's first lazy route). A panel on the reading side (left in English, right in
 * Arabic) with the layer tabs the person may see, the site, the layer's filters, "{0} not on the map" and the list of what is in view; the
 * map fills the rest, its zoom buttons on the far side. On the Work layer an area can be selected and its jobs given to a person or a crew;
 * a right-click, a long-press or "Report a problem here" opens a request or a work order at the spot. With maps off nothing of the map
 * loads: a plain "Maps are off" instead.
 */
type Tool = 'none' | 'rectangle' | 'polygon' | 'report';
type WorkOptions = Omit<WorkFilters, 'siteId'>;
type Rows = { assets: AssetRow[]; work: WorkRow[]; permits: PermitRow[] };
type Popup =
  | { kind: 'asset'; id: string; number: string; status: string; band: HealthBand | null }
  | { kind: 'place'; placeKind: 'site' | 'location'; id: string; name: string; count: number }
  | { kind: 'line' | 'defect'; id: string; number: string }
  | { kind: 'work'; row: WorkRow }
  | { kind: 'permit'; row: PermitRow };

const LAYERS: Layer[] = ['assets', 'work', 'permits'];
const ALL_WORK: WorkOptions = { due: 'all', type: [], priority: [], tradeId: null, teamId: null, employeeId: null, unassigned: false };
const NO_SOURCES: MapSource[] = [];
/** Holding a finger this long on the map reports a problem there. */
const LONG_PRESS_MS = 600;

/** The layers a click on the map can open, by tab (only those on the map are asked). */
const clickable = (tab: Layer, colour: ColourBy): string[] =>
  tab === 'assets' ? [`assets-${colour}-clusters`, `assets-${colour}-points`, 'places-squares', 'lines-defect-point', 'lines-defect-segment', 'lines-line']
    : tab === 'work' ? ['work-clusters', 'work-points', 'work-overdue'] : ['permits-clusters', 'permits-points'];

function popupOf(source: string, p: Record<string, unknown>, rows: Rows): Popup | null {
  const id = String(p.id ?? '');
  if (source.startsWith('assets-')) return { kind: 'asset', id, number: String(p.number ?? ''), status: String(p.status ?? ''), band: (p.band as HealthBand | undefined) ?? null };
  if (source === 'places') return { kind: 'place', placeKind: p.kind === 'site' ? 'site' : 'location', id, name: String(p.name ?? ''), count: Number(p.count ?? 0) };
  if (source === 'lines') return { kind: p.kind === 'defect' ? 'defect' : 'line', id, number: String(p.number ?? '') };
  if (source === 'work') { const row = rows.work.find((r) => r.id === id); return row ? { kind: 'work', row } : null; }
  if (source === 'permits') { const row = rows.permits.find((r) => r.id === id); return row ? { kind: 'permit', row } : null; }
  return null;
}

const positionOf = (p?: MapPosition | null): LatLng | null => (p ? { lat: p.lat, lng: p.lng } : null);

export default function MapPage() {
  const { me, can } = useAuth();
  if (!mapsOn(me) || !me?.maps) return <MapsOff canSettings={can(P.settingsManage)} setUp={!!me?.maps?.styleUrl} />;
  // No layer this person may see (neither assets.view nor workorders.view): say so, and MapLibre never loads (final review M-j).
  if (!can(P.assetsView) && !can(P.woView)) return <NoMap text="map.nothingToShow" />;
  return <MapScreen styleUrl={me.maps.styleUrl} />;
}

/**
 * Maps are off (the organization's switch, or no map style on the server): no map, so MapLibre never loads (review of Task 12). With no
 * style on the server there is nothing to turn on in Settings (the Maps card is hidden), so it says so without the link (final review M-i).
 */
function MapsOff({ canSettings, setUp }: { canSettings: boolean; setUp: boolean }) {
  const { t } = useTranslation();
  return <NoMap text={setUp ? 'map.off' : 'map.notSetUp'} link={setUp && canSettings ? <Anchor component={Link} to="/settings/organization" fz="sm">{t('map.offSettings')}</Anchor> : null} />;
}

/** The Map page without a map: the title and one plain sentence (and a link, when there is something to do about it). */
function NoMap({ text, link }: { text: string; link?: ReactNode }) {
  const { t } = useTranslation();
  return (
    <Stack gap="md">
      <PageHeader title={t('map.title')} />
      <Paper withBorder p="lg">
        <Stack gap="xs">
          <Text>{t(text)}</Text>
          {link}
        </Stack>
      </Paper>
    </Stack>
  );
}

/** The page's frame: the panel on the reading side, the map beside it with the fallback banner (C24) over it. */
export function MapLayout({ side, panel, blank, onRetry, children }: { side: 'left' | 'right'; panel: ReactNode; blank: boolean; onRetry: () => void; children: ReactNode }) {
  return (
    <Flex gap="sm" direction={{ base: 'column', sm: 'row' }} style={{ flex: 1, minHeight: 0 }}>
      <Paper withBorder data-side={side} w={{ base: '100%', sm: 340 }} mah={{ base: '45dvh', sm: '100%' }}
        style={{ display: 'flex', flexDirection: 'column', minHeight: 0, flexShrink: 0 }}>
        {panel}
      </Paper>
      <div style={{ position: 'relative', flex: 1, minHeight: 320 }}>
        {children}
        {blank && <FallbackBanner onRetry={onRetry} />}
      </div>
    </Flex>
  );
}

function MapScreen({ styleUrl }: { styleUrl: string }) {
  const { t, i18n } = useTranslation();
  const { me, can, terms } = useAuth();
  const qc = useQueryClient();
  const { zone } = useOrgTime();
  const [params] = useSearchParams();
  const focus = useMemo(() => focusFrom(params), [params]);
  const canAssets = can(P.assetsView);
  const canWork = can(P.woView);
  const canGive = can(P.woEdit);
  const canReport = canAssets && (can(P.requestsCreate) || can(P.woCreate));
  const tabs = LAYERS.filter((x) => (x === 'assets' ? canAssets : canWork));

  const [tab, setTab] = useState<Layer>(() => (focus?.kind === 'workOrder' && canWork ? 'work' : tabs[0] ?? 'assets'));
  const [siteId, setSiteId] = useState<string | null>(() => focus?.siteId ?? getSite()); // a focus link's site wins for this view (F9)
  const [colour, setColour] = useState<ColourBy>('status');
  const [work, setWork] = useState<WorkOptions>(ALL_WORK);
  const filters = useMemo<WorkFilters>(() => ({ ...work, siteId }), [work, siteId]);
  const [map, setMap] = useState<MapLibreMap | null>(null);
  const [bounds, setBounds] = useState<Bounds | null>(null);
  const [blank, setBlank] = useState(false);
  const retryRef = useRef<() => void>(() => {});
  const [popup, setPopup] = useState<Popup | null>(null);
  const [tool, setTool] = useState<Tool>('none');
  const [draft, setDraft] = useState<LatLng[]>([]);
  const [selection, setSelection] = useState<{ key: number; shape: Shape; jobs: AreaJob[] } | null>(null);
  const [report, setReport] = useState<LatLng | null>(null);
  const [request, setRequest] = useState<(ReportChoice & { spot: LatLng }) | null>(null);

  const assets = useMapAssets(siteId, colour, canAssets && tab === 'assets');
  const workAnswer = useMapWork(filters, canWork && tab === 'work');
  const permits = useMapPermits(siteId, canWork && tab === 'permits');
  const answer = tab === 'assets' ? assets.data : tab === 'work' ? workAnswer.data : permits.data;
  const loading = tab === 'assets' ? assets.isLoading : tab === 'work' ? workAnswer.isLoading : permits.isLoading;
  const rows = useMemo<Rows>(() => ({
    assets: assetRows(assets.data?.points ?? []), work: workRows(workAnswer.data?.points ?? []), permits: permitRows(permits.data?.points ?? []),
  }), [assets.data, workAnswer.data, permits.data]);

  // What the map's own handlers read, so they are bound once per map.
  const live = useRef({ tab, tool, colour, rows, canReport });
  useEffect(() => { live.current = { tab, tool, colour, rows, canReport }; });

  const corner = useRef<LatLng | null>(null);
  const corners = useRef<LatLng[]>([]);
  const drag = useRef<{ at: LatLng; x: number; y: number } | null>(null);
  const resetDraw = useCallback(() => { corner.current = null; corners.current = []; drag.current = null; setDraft([]); }, []);
  /** The jobs inside the drawn area, as they were when it was drawn (C18); over 500 the panel refuses to give them. */
  const finishArea = useCallback((shape: Shape) => {
    const list = live.current.rows.work;
    const inside = new Set(selectInShape(list, shape).ids);
    const jobs = list.filter((r) => inside.has(r.id)).map((r) => ({ id: r.id, number: r.number, dueDate: r.dueDate, assigned: r.assigned, overdue: r.overdue }));
    setSelection({ key: Date.now(), shape, jobs });
    setTool('none');
    resetDraw();
  }, [resetDraw]);
  const cancelTool = useCallback(() => { setTool('none'); resetDraw(); }, [resetDraw]);
  const startTool = (next: Tool) => {
    resetDraw();
    setPopup(null);
    setReport(null);
    if (next !== 'report') setSelection(null);
    setTool((cur) => (cur === next ? 'none' : next));
  };

  // Focus: the record "Show on map" asked for, at its resolved point (the record's `position`, or the job's point on the work layer).
  const focusAsset = useQuery({ queryKey: ['asset', focus?.id], queryFn: () => get<AssetDetail>(`/assets/${focus!.id}`), enabled: focus?.kind === 'asset' });
  const focusLocation = useQuery({ queryKey: ['location', focus?.id], queryFn: () => get<LocationDetail>(`/locations/${focus!.id}`), enabled: focus?.kind === 'location' });
  const focusJob = focus?.kind === 'workOrder' ? rows.work.find((r) => r.id === focus.id) : undefined;
  const focusReady = !focus || (focus.kind === 'asset' ? !!focusAsset.data || focusAsset.isError
    : focus.kind === 'location' ? !!focusLocation.data || focusLocation.isError : !!workAnswer.data || workAnswer.isError || !canWork);
  const focusPoint = useMemo(() => (focus?.kind === 'asset' ? positionOf(focusAsset.data?.position)
    : focus?.kind === 'location' ? positionOf(focusLocation.data?.position) : focusJob?.point ?? null), [focus, focusAsset.data, focusLocation.data, focusJob]);
  const focused = useRef(false);
  const fitted = useRef<string | null>(null);
  useEffect(() => {
    if (!map) return;
    if (focus && !focused.current) {
      if (!focusReady) return;
      focused.current = true;
      if (focusPoint) {
        fitted.current = siteId ?? '';
        map.jumpTo({ center: [focusPoint.lng, focusPoint.lat], zoom: 16 });
        if (focusJob) setPopup({ kind: 'work', row: focusJob });
        const a = focus.kind === 'asset' ? focusAsset.data : undefined;
        if (a) setPopup({ kind: 'asset', id: a.id, number: a.assetNumber, status: a.status, band: null });
        return;
      }
    }
    // Otherwise the map fits the layer's points once, and again when the site changes.
    const key = siteId ?? '';
    if (fitted.current === key || !answer) return;
    const points = [...rows[tab].map((r) => r.point), ...(tab === 'assets' ? (assets.data?.places ?? []).map(([, , , lat, lng]) => ({ lat, lng })) : [])];
    if (points.length === 0) return;
    fitted.current = key;
    const lats = points.map((p) => p.lat);
    const lngs = points.map((p) => p.lng);
    const [south, north, west, east] = [Math.min(...lats), Math.max(...lats), Math.min(...lngs), Math.max(...lngs)];
    if (south === north && west === east) map.jumpTo({ center: [west, south], zoom: 15 });
    else map.fitBounds([[west, south], [east, north]], { padding: 48, maxZoom: 15, duration: 0 });
  }, [map, focus, focusReady, focusPoint, focusJob, focusAsset.data, answer, rows, tab, siteId, assets.data]);

  // The map's own events: the view (for the list), clicks (popups, drawing, the report spot), right-click and long-press.
  useEffect(() => {
    if (!map) return;
    const ll = (e: { lngLat: { lat: number; lng: number } }): LatLng => ({ lat: e.lngLat.lat, lng: e.lngLat.lng });
    const rect = (a: LatLng, b: LatLng): Shape => ({ kind: 'rectangle', a, b });
    const layersHere = () => clickable(live.current.tab, live.current.colour).filter((id) => map.getLayer(id));
    const reportAt = (at: LatLng) => { setTool('none'); resetDraw(); setPopup(null); setReport(at); };
    const onMove = () => {
      const b = map.getBounds();
      setBounds(viewBounds(b.getWest(), b.getSouth(), b.getEast(), b.getNorth()));
    };
    const onClick = (e: MapMouseEvent) => {
      const s = live.current;
      if (s.tool === 'report') { reportAt(ll(e)); return; }
      if (s.tool === 'polygon') {
        const p = ll(e);
        const last = corners.current[corners.current.length - 1];
        if ((last && last.lat === p.lat && last.lng === p.lng) || corners.current.length >= MAX_CORNERS) return;
        corners.current = [...corners.current, p];
        setDraft(corners.current);
        return;
      }
      if (s.tool === 'rectangle') {
        if (!corner.current) { corner.current = ll(e); setDraft([corner.current]); } else finishArea(rect(corner.current, ll(e)));
        return;
      }
      const layers = layersHere();
      const f = layers.length > 0 ? map.queryRenderedFeatures(e.point, { layers })[0] : undefined;
      if (!f) { setPopup(null); return; }
      const p = (f.properties ?? {}) as Record<string, unknown>;
      if (p.cluster) {
        const at = (f.geometry as { coordinates: [number, number] }).coordinates;
        map.getSource<GeoJSONSource>(f.source)?.getClusterExpansionZoom(Number(p.cluster_id)).then((zoom) => map.easeTo({ center: at, zoom }), () => {});
        return;
      }
      setReport(null);
      setPopup(popupOf(f.source, p, s.rows));
    };
    const onDblClick = (e: MapMouseEvent) => {
      if (live.current.tool !== 'polygon') return;
      e.preventDefault();
      if (corners.current.length >= 3) finishArea({ kind: 'polygon', corners: corners.current });
    };
    // A rectangle by dragging (the map does not pan while the tool is on), or by two clicks or taps on its opposite corners.
    const onDown = (e: MapMouseEvent) => {
      if (live.current.tool === 'rectangle' && e.originalEvent.button === 0) drag.current = { at: ll(e), x: e.point.x, y: e.point.y };
    };
    const onMouseMove = (e: MapMouseEvent) => {
      const s = live.current;
      if (s.tool === 'rectangle') {
        const from = drag.current?.at ?? corner.current;
        if (from) setDraft([from, ll(e)]);
        return;
      }
      if (s.tool !== 'none') return;
      const layers = layersHere();
      map.getCanvas().style.cursor = layers.length > 0 && map.queryRenderedFeatures(e.point, { layers }).length > 0 ? 'pointer' : '';
    };
    const onUp = (e: MapMouseEvent) => {
      const d = drag.current;
      drag.current = null;
      if (d && live.current.tool === 'rectangle' && Math.hypot(e.point.x - d.x, e.point.y - d.y) > 6) finishArea(rect(d.at, ll(e)));
    };
    const onContext = (e: MapMouseEvent) => {
      if (!live.current.canReport) return;
      e.preventDefault();
      reportAt(ll(e));
    };
    let press: ReturnType<typeof setTimeout> | undefined;
    const onTouchStart = (e: MapTouchEvent) => {
      clearTimeout(press);
      if (!live.current.canReport || live.current.tool !== 'none' || e.points.length !== 1) return;
      const at = ll(e);
      press = setTimeout(() => reportAt(at), LONG_PRESS_MS);
    };
    const cancelPress = () => clearTimeout(press);
    // The squares' image, whenever a style (the server's or the blank one) asks for it.
    const onMissing = (e: { id: string }) => {
      if (e.id !== SQUARE_IMAGE || map.hasImage(SQUARE_IMAGE)) return;
      const img = squareImage();
      map.addImage(SQUARE_IMAGE, { width: img.width, height: img.height, data: img.data }, { stretchX: img.stretch, stretchY: img.stretch, content: img.content });
    };
    map.on('moveend', onMove);
    map.on('click', onClick);
    map.on('dblclick', onDblClick);
    map.on('mousedown', onDown);
    map.on('mousemove', onMouseMove);
    map.on('mouseup', onUp);
    map.on('contextmenu', onContext);
    map.on('touchstart', onTouchStart);
    map.on('touchmove', cancelPress);
    map.on('touchend', cancelPress);
    map.on('touchcancel', cancelPress);
    map.on('styleimagemissing', onMissing);
    onMove();
    return () => {
      clearTimeout(press);
      map.off('moveend', onMove);
      map.off('click', onClick);
      map.off('dblclick', onDblClick);
      map.off('mousedown', onDown);
      map.off('mousemove', onMouseMove);
      map.off('mouseup', onUp);
      map.off('contextmenu', onContext);
      map.off('touchstart', onTouchStart);
      map.off('touchmove', cancelPress);
      map.off('touchend', cancelPress);
      map.off('touchcancel', cancelPress);
      map.off('styleimagemissing', onMissing);
    };
  }, [map, finishArea, resetDraw]);

  // While a tool is on: a crosshair, no panning for the rectangle, no double-click zoom for the polygon, and Escape stops it.
  useEffect(() => {
    if (!map || tool === 'none') return;
    const canvas = map.getCanvas();
    canvas.style.cursor = 'crosshair';
    if (tool === 'rectangle') map.dragPan.disable();
    if (tool === 'polygon') map.doubleClickZoom.disable();
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') cancelTool(); };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
      canvas.style.cursor = '';
      map.dragPan.enable();
      map.doubleClickZoom.enable();
    };
  }, [map, tool, cancelTool]);

  // Each layer's sources are built once per answer, so MapView re-sends a source's data only when it changed.
  const assetSources = useMemo(() => (assets.data
    ? [lineSource(assets.data.lines), placeSource(assets.data.places), assetSource(assets.data.points, colour)] : NO_SOURCES), [assets.data, colour]);
  const workSources = useMemo(() => (workAnswer.data ? [roundSource(workAnswer.data.rounds), workSource(workAnswer.data.points)] : NO_SOURCES), [workAnswer.data]);
  const permitSources = useMemo(() => (permits.data ? [permitSource(permits.data.points)] : NO_SOURCES), [permits.data]);
  const drawSources = useMemo(() => {
    const dragging: Shape | null = tool === 'rectangle' && draft.length === 2 ? { kind: 'rectangle', a: draft[0], b: draft[1] } : null;
    const shape = dragging ?? (tool === 'none' ? selection?.shape ?? null : null);
    const points = tool === 'polygon' || (tool === 'rectangle' && draft.length === 1) ? draft : [];
    return shape || points.length > 0 ? [selectionSource(shape, points)] : NO_SOURCES;
  }, [tool, draft, selection]);
  const spotSources = useMemo(() => (report ? [spotSource(report)] : NO_SOURCES), [report]);
  const sources = useMemo(() => [
    ...(tab === 'assets' ? assetSources : tab === 'work' ? [...workSources, ...drawSources] : permitSources), ...spotSources,
  ], [tab, assetSources, workSources, permitSources, drawSources, spotSources]);

  const changeTab = (v: string | null) => {
    if (!v) return;
    setTab(v as Layer);
    setPopup(null);
    setSelection(null);
    cancelTool();
  };
  const changeSite = (v: string | null) => {
    setSiteId(v);
    setWork((w) => ({ ...w, teamId: null, employeeId: null }));
    setPopup(null);
    setSelection(null);
  };

  const listed = inView<{ point: LatLng }>(rows[tab], bounds);
  const today = dayIn(new Date(), zone);
  const sites = (me?.access?.sites ?? []).filter((s) => s.isActive || s.id === siteId).map((s) => ({ value: s.id, label: s.name }));
  const side = i18n.dir() === 'rtl' ? 'right' : 'left';

  const panel = (
    <ScrollArea type="auto" style={{ flex: 1 }} offsetScrollbars>
      <Stack gap="sm" p="sm">
        <Tabs value={tab} onChange={changeTab}>
          <Tabs.List data-help="map.tabs" grow>
            {tabs.map((x) => <Tabs.Tab key={x} value={x}>{x === 'assets' ? terms.assets : x === 'work' ? t('map.work') : t('nav.permits')}</Tabs.Tab>)}
          </Tabs.List>
        </Tabs>
        <Select data-help="map.site" size="xs" label={terms.site} placeholder={t('common.all')} data={sites} value={siteId} onChange={changeSite} clearable searchable />
        {tab === 'assets' && (
          <Stack gap={4}>
            <Text fz="xs" fw={500}>{t('map.colourBy')}</Text>
            <SegmentedControl data-help="map.colour" size="xs" fullWidth value={colour} onChange={(v) => { setColour(v as ColourBy); setPopup(null); }}
              data={[{ value: 'status', label: t('common.status') }, { value: 'health', label: t('map.health') }]} />
          </Stack>
        )}
        {tab === 'work' && <WorkFilterFields siteId={siteId} value={work} onChange={(v) => { setWork(v); setSelection(null); }} />}
        {tab === 'work' && canGive && (
          <Stack gap={4}>
            <Group gap={6} wrap="nowrap" justify="space-between">
              <Text fz="xs" fw={500}>{t('map.selectArea')}</Text>
              <Button.Group data-help="map.select-area">
                <Button size="compact-xs" variant={tool === 'rectangle' ? 'filled' : 'default'} onClick={() => startTool('rectangle')}>{t('map.rectangle')}</Button>
                <Button size="compact-xs" variant={tool === 'polygon' ? 'filled' : 'default'} onClick={() => startTool('polygon')}>{t('map.polygon')}</Button>
              </Button.Group>
            </Group>
            {tool === 'rectangle' && <Text fz="xs" c="dimmed">{t('map.rectangleHint')}</Text>}
            {tool === 'polygon' && (
              <Group gap={6} wrap="nowrap">
                <Text fz="xs" c="dimmed" style={{ flex: 1 }}>{t('map.polygonHint')}</Text>
                <Button size="compact-xs" disabled={draft.length < 3} onClick={() => finishArea({ kind: 'polygon', corners: corners.current })}>{t('map.finish')}</Button>
                <Button size="compact-xs" variant="default" onClick={cancelTool}>{t('common.cancel')}</Button>
              </Group>
            )}
          </Stack>
        )}
        {canReport && (
          <Stack gap={4}>
            <Button data-help="map.report-here" size="xs" variant={tool === 'report' ? 'filled' : 'light'} onClick={() => startTool('report')}>{t('map.report')}</Button>
            {tool === 'report' && <Text fz="xs" c="dimmed">{t('map.tapToReport')}</Text>}
          </Stack>
        )}
        {selection && tab === 'work' && (
          <Paper data-help="map.area" withBorder p="xs">
            <AreaGive key={selection.key} jobs={selection.jobs} siteId={siteId} filters={filters} onClose={() => setSelection(null)}
              onGiven={() => { void qc.invalidateQueries({ queryKey: ['map'] }); void qc.invalidateQueries({ queryKey: ['work-orders'] }); }} />
          </Paper>
        )}
        {answer && answer.notOnMap > 0 && (
          <Anchor data-help="map.not-on-map" component={Link} to={notOnMapLink(tab, tab === 'work' ? filters : { siteId }, today)} fz="sm">{t('map.notOnMap', { n: fmtNumber(answer.notOnMap) })}</Anchor>
        )}
        {answer?.truncated && <Text fz="xs" c="orange">{t('map.truncated', { n: fmtNumber(truncatedCap(tab)) })}</Text>}
        {focusJobMissing(focus, rows.work, !!workAnswer.data) && <Text fz="xs" c="orange" role="status">{t('map.jobNotOnMap')}</Text>}
        <Stack data-help="map.list" gap={2}>
          {loading && <Loader size="xs" />}
          {answer && listed.rows.length === 0 && <Text fz="xs" c="dimmed">{t('map.noneInView')}</Text>}
          {listed.rows.map((row) => <ListRow key={rowView(tab, row, colour, t).to} view={rowView(tab, row, colour, t)} />)}
          {listed.more && <Text fz="xs" c="dimmed" mt={4}>{t('map.zoomInMore')}</Text>}
        </Stack>
      </Stack>
    </ScrollArea>
  );

  return (
    <Stack gap={0} mih={480} h="calc(100dvh - 56px - 2 * var(--mantine-spacing-lg))">
      <PageHeader title={t('map.title')} />
      <MapLayout side={side} panel={panel} blank={blank} onRetry={() => retryRef.current()}>
        <MapView helpProps={{ 'data-help': 'map.canvas' }} styleUrl={styleUrl} sources={sources} onMap={setMap} banner={false}
          onFallback={(isBlank, retry) => { setBlank(isBlank); retryRef.current = retry; }} />
        {(report || popup) && (
          <Box pos="absolute" bottom={32} style={{ insetInlineStart: 8, zIndex: 3, width: 'min(340px, calc(100% - 16px))' }}>
            {report ? (
              <ReportHere key={`${report.lat},${report.lng}`} point={report} onClose={() => setReport(null)}
                onRequest={(choice) => { setRequest({ ...choice, spot: report }); setReport(null); }} />
            ) : popup && <PopupCard popup={popup} colour={colour} onClose={() => setPopup(null)} />}
          </Box>
        )}
      </MapLayout>
      {request && (
        <RequestFormModal opened onClose={() => setRequest(null)} assetId={request.assetId ?? undefined} spot={request.spot}
          place={request.siteId ? { siteId: request.siteId, locationId: request.locationId } : undefined} />
      )}
    </Stack>
  );
}

/** The work layer's filters: due (the organization's day), type, priority, trade, team, person, Not assigned. */
function WorkFilterFields({ siteId, value, onChange }: { siteId: string | null; value: WorkOptions; onChange: (v: WorkOptions) => void }) {
  const { t } = useTranslation();
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const { data: teams } = useTeams(siteId);
  const { data: people } = useEmployees(siteId);
  const set = (patch: Partial<WorkOptions>) => onChange({ ...value, ...patch });
  return (
    <Stack gap={6}>
      <Text fz="xs" fw={500}>{t('wo.due')}</Text>
      <SegmentedControl size="xs" fullWidth value={value.due} onChange={(v) => set({ due: v as Due })}
        data={[{ value: 'all', label: t('common.all') }, { value: 'overdue', label: t('wo.overdue') }, { value: 'today', label: t('map.today') }, { value: 'week', label: t('map.thisWeek') }]} />
      <MultiSelect size="xs" placeholder={value.type.length ? undefined : t('workType.label')} data={listItems('workType', t, null, true)} value={value.type}
        onChange={(v) => set({ type: v })} clearable />
      <MultiSelect size="xs" placeholder={value.priority.length ? undefined : t('priority.label')} data={listItems('priority', t, null, true)} value={value.priority}
        onChange={(v) => set({ priority: v })} clearable />
      <Select size="xs" placeholder={t('wo.trade')} data={(trades ?? []).filter((x) => x.isActive || x.id === value.tradeId).map((x) => ({ value: x.id, label: x.name }))}
        value={value.tradeId} onChange={(v) => set({ tradeId: v })} clearable searchable />
      <Select size="xs" placeholder={t('teams.team')} data={teamOptions(teams, value.teamId)} value={value.teamId} onChange={(v) => set({ teamId: v })} clearable searchable />
      <Select size="xs" placeholder={t('wo.filterAssignee')} data={(people ?? []).map((p) => ({ value: p.id, label: p.fullName }))} value={value.employeeId}
        onChange={(v) => set({ employeeId: v })} clearable searchable disabled={value.unassigned} />
      <Switch size="xs" label={t('map.notAssigned')} checked={value.unassigned}
        onChange={(e) => set({ unassigned: e.currentTarget.checked, employeeId: e.currentTarget.checked ? null : value.employeeId })} />
    </Stack>
  );
}

const Dot = ({ colour }: { colour: string }) => <Box w={10} h={10} style={{ borderRadius: '50%', background: colour, flexShrink: 0 }} />;

type RowView = { to: string; number: string; dot: string; detail: string; late: boolean };

/** What a row of the list shows: its colour (as on the map), its number, and its status, band or due day. */
function rowView(tab: Layer, row: { point: LatLng }, colour: ColourBy, t: TFunction): RowView {
  if (tab === 'assets') {
    const r = row as AssetRow;
    const detail = colour === 'health' ? (r.band ? t(`healthTab.band.${r.band}`) : '') : t(`status.${r.status}`);
    return { to: r.to, number: r.number, dot: assetColour(r.status, r.band, colour), detail, late: false };
  }
  if (tab === 'work') {
    const r = row as WorkRow;
    return { to: r.to, number: r.number, dot: workColour(r.status), detail: [t(`woStatus.${r.status}`), r.dueDate ? fmtDate(r.dueDate) : ''].filter(Boolean).join(' · '), late: r.overdue };
  }
  const r = row as PermitRow;
  return { to: r.to, number: r.number, dot: permitColour(r.status), detail: t(`permitStatus.${r.status}`), late: false };
}

/** One row of the list beside the map: it opens the record. */
function ListRow({ view }: { view: RowView }) {
  return (
    <UnstyledButton component={Link} to={view.to} px={6} py={4} style={{ borderRadius: 4 }}>
      <Group gap={8} wrap="nowrap">
        <Dot colour={view.dot} />
        <Text fz="sm" fw={500} truncate style={{ flex: 1, minWidth: 0 }}>{view.number}</Text>
        <Text fz="xs" c={view.late ? 'red' : 'dimmed'} truncate>{view.detail}</Text>
      </Group>
    </UnstyledButton>
  );
}

/** What a click on the map shows: an asset, a square's assets, a line or its defect, a job, or a permit (its detail fetched on the click). */
function PopupCard({ popup, colour, onClose }: { popup: Popup; colour: ColourBy; onClose: () => void }) {
  const { t } = useTranslation();
  const { at } = useOrgTime();
  const [now] = useState(() => new Date());
  const assetId = popup.kind === 'asset' ? popup.id : null;
  const place = popup.kind === 'place' ? popup : null;
  const permitId = popup.kind === 'permit' ? popup.row.id : null;
  const { data: asset } = useQuery({ queryKey: ['asset', assetId], queryFn: () => get<AssetDetail>(`/assets/${assetId}`), enabled: !!assetId });
  const { data: placeAssets } = useQuery({
    queryKey: ['assets', 'map-square', place?.placeKind, place?.id],
    queryFn: () => get<Paged<AssetListItem>>('/assets', place!.placeKind === 'site'
      ? { siteId: place!.id, pageSize: 10, sort: 'assetNumber' } : { locationId: place!.id, includeSubLocations: true, pageSize: 10, sort: 'assetNumber' }),
    enabled: !!place,
  });
  const { data: permit } = useQuery({ queryKey: ['permit', permitId], queryFn: () => get<PermitDetail>(`/permits/${permitId}`), enabled: !!permitId });

  let body: ReactNode;
  if (popup.kind === 'asset') {
    const label = colour === 'health' ? (popup.band ? t(`healthTab.band.${popup.band}`) : null) : t(`status.${popup.status}`);
    body = (
      <>
        <Anchor component={Link} to={`/assets/${popup.id}`} fw={600}>{popup.number}</Anchor>
        {asset && <Text fz="sm" truncate>{asset.name}</Text>}
        {label && <Group gap={6}><Dot colour={assetColour(popup.status, popup.band, colour)} /><Text fz="xs">{label}</Text></Group>}
      </>
    );
  } else if (popup.kind === 'place') {
    const viewAll = popup.placeKind === 'site' ? `/assets?siteId=${popup.id}` : `/assets?locationId=${popup.id}`;
    body = (
      <>
        <Text fw={600} truncate>{popup.name}</Text>
        <Text fz="xs" c="dimmed">{t('map.squareCount', { count: popup.count, n: fmtNumber(popup.count) })}</Text>
        {placeAssets ? placeAssets.items.map((a) => (
          <Anchor key={a.id} component={Link} to={`/assets/${a.id}`} fz="sm" truncate>{a.assetNumber} · {a.name}</Anchor>
        )) : <Loader size="xs" />}
        <Anchor component={Link} to={viewAll} fz="xs">{t('common.viewAll')}</Anchor>
      </>
    );
  } else if (popup.kind === 'work') {
    const r = popup.row;
    body = (
      <>
        <Anchor component={Link} to={r.to} fw={600}>{r.number}</Anchor>
        <Group gap={6}>
          <Dot colour={workColour(r.status)} />
          <Text fz="xs">{t(`woStatus.${r.status}`)} · {t(`priority.${r.priority}`)}</Text>
          {r.overdue && <Badge size="xs" color="red" variant="light">{t('wo.overdue')}</Badge>}
        </Group>
        {r.dueDate && <Text fz="xs" c="dimmed">{t('wo.due')}: {fmtDate(r.dueDate)}</Text>}
        {!r.assigned && <Text fz="xs" c="dimmed">{t('map.notAssigned')}</Text>}
      </>
    );
  } else if (popup.kind === 'permit') {
    const r = popup.row;
    const shown = shownStatus({ status: r.status as PermitStatus, validTo: r.validTo }, now);
    const left = r.status === 'Issued' && r.validTo ? permitEndsIn(r.validTo, now, t) : null;
    body = (
      <>
        <Anchor component={Link} to={r.to} fw={600}>{r.number}</Anchor>
        {permit ? (
          <>
            <Text fz="sm" truncate>{pick(permit.type.name, permit.type.nameAr)}</Text>
            <Text fz="xs" c="dimmed" truncate>{permit.holder.name}</Text>
          </>
        ) : <Loader size="xs" />}
        <Group gap={6}>
          <Dot colour={permitColour(r.status)} />
          <Text fz="xs">{t(shown === 'Expired' ? 'safety.wo.expired' : `permitStatus.${shown}`)}</Text>
          {left && r.validTo && <Text fz="xs" c="dimmed" title={at(r.validTo)}>{left}</Text>}
        </Group>
        <Group gap="sm">
          <Anchor component={Link} to={r.to} fz="xs">{t('map.openPermit')}</Anchor>
          <Anchor component={Link} to="/permits/board" fz="xs">{t('permits.board.title')}</Anchor>
        </Group>
      </>
    );
  } else {
    // A line or a defect on it (a union discriminant, so it is the last branch: TypeScript does not narrow it out of an else).
    body = <Anchor component={Link} to={popup.kind === 'line' ? `/assets/${popup.id}` : `/work-orders/${popup.id}`} fw={600}>{popup.number}</Anchor>;
  }
  return (
    <Paper withBorder shadow="md" p="sm" role="dialog">
      <Group justify="space-between" align="flex-start" wrap="nowrap" gap="xs">
        <Stack gap={4} style={{ minWidth: 0, flex: 1 }}>{body}</Stack>
        <CloseButton size="sm" onClick={onClose} aria-label={t('common.close')} />
      </Group>
    </Paper>
  );
}
