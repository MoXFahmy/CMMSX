import { useMemo, useState } from 'react';
import { useMediaQuery } from '@mantine/hooks';
import { Anchor, Badge, Box, Button, Card, Center, Group, Loader, NumberInput, Select, SimpleGrid, Stack, Switch, Text, TextInput, ThemeIcon, Title, Alert, useDirection } from '@mantine/core';
import { DatePickerInput } from '@mantine/dates';
import { BarChart, DonutChart } from '@mantine/charts';
import { useChartAxes } from '@/components/chartDirection';
import { CHART_HIGHLIGHT, chartSeries, chartTheme, groupSlices, isCurrentPeriod, sliceColor } from '@/components/chartColors';
import { StatusChip } from '@/components/StatusChip';
import type { Tone } from '@/components/tones';
import { useQuery } from '@tanstack/react-query';
import { Link, useParams, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable, type DataTableSortStatus } from 'mantine-datatable';
import dayjs from 'dayjs';
import { IconAlertTriangle, IconBox, IconChartBar, IconChartLine, IconCoin, IconDeviceFloppy, IconDownload, IconPackage, IconPrinter, IconSearch, IconShoppingCart, IconTool } from '@tabler/icons-react';
import { get } from '@/api/client';
import type { AssetDetail, ReportColumnType, ReportDef, ReportResult } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { useHierarchy } from '@/components/LocationPicker';
import { usePlaceFields } from '@/components/place/usePlaceFields';
import { reportPlacePatch, reportPlaceValue } from './reportPlace';
import { CostCentrePicker, useCostCentres } from '@/components/CostCentrePicker';
import { PrintHeader } from '@/components/PrintHeader';
import { printFilters } from './printFilters';
import { isTree, PLAN_PARTS, planText, rowLink, statusColor, treeRows, type PlanCell } from './reportCells';
import { ReportKpis } from './ReportKpis';
import { localToday, PRESETS } from './presets';
import { fmtDate, fmtDateTime, fmtNumber, fmtPrice } from '@/components/utils';
import { downloadCsv } from '../inventory/InventoryPage';
import { groupData, useAssetGroups } from '@/components/ReferencePickers';
import { ReportColumnPicker } from './ReportColumnPicker';
import { SaveReportModal } from './SaveReportModal';
import { SavedReportsSection } from './SavedReportsSection';
import { choicesFromView, shownColumns } from './savedReports';

const CATEGORY_ICON: Record<string, typeof IconTool> = { Work: IconTool, Reliability: IconAlertTriangle, Costs: IconCoin, Assets: IconBox, Inventory: IconPackage, Purchasing: IconShoppingCart };
const STATUS_TONE: Record<'red' | 'orange' | 'gray', Tone> = { red: 'stopped', orange: 'warning', gray: 'neutral' };

export function ReportsPage() {
  const { t } = useTranslation();
  const { data, isLoading } = useQuery({ queryKey: ['reports'], queryFn: () => get<ReportDef[]>('/reports') });
  const [filter, setFilter] = useState('');
  const groups = useMemo(() => {
    const list = (data ?? []).filter((r) => !filter || `${r.title} ${r.description}`.toLowerCase().includes(filter.toLowerCase()));
    return Object.entries(list.reduce<Record<string, ReportDef[]>>((a, r) => { (a[r.category] ??= []).push(r); return a; }, {}));
  }, [data, filter]);
  return (
    <>
      <PageHeader title={t('rep.title')} subtitle={t('rep.subtitle')}
        actions={<>
          <Button component={Link} to="/reports/kpis" variant="default" leftSection={<IconChartLine size={16} />}>{t('rep.kpis.link')}</Button>
          <TextInput placeholder={t('rep.find')} leftSection={<IconSearch size={16} />} value={filter} onChange={(e) => setFilter(e.currentTarget.value)} w={240} />
        </>} />
      {isLoading && <Center h={200}><Loader /></Center>}
      <Stack gap="xl">
        <SavedReportsSection filter={filter} />
        {groups.map(([cat, reports]) => {
          const Icon = CATEGORY_ICON[cat] ?? IconChartBar;
          return (
            <div key={cat}>
              <Group gap="xs" mb="sm"><ThemeIcon variant="light" color="action" size="md"><Icon size={16} /></ThemeIcon><Title order={4}>{t(`rep.cat.${cat}`)}</Title></Group>
              <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }}>
                {reports.map((r) => (
                  <Card key={r.key} component={Link} to={`/reports/${r.key}`} className="hover-card" padding="lg">
                    <Text fw={600}>{r.title}</Text>
                    <Text fz="sm" c="dimmed" mt={4}>{r.description}</Text>
                  </Card>
                ))}
              </SimpleGrid>
            </div>
          );
        })}
      </Stack>
    </>
  );
}

export function ReportViewPage() {
  const { t } = useTranslation();
  const { key = '' } = useParams();
  const { me, can } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const [params, setParams] = useSearchParams();
  const { data: catalog } = useQuery({ queryKey: ['reports'], queryFn: () => get<ReportDef[]>('/reports') });
  const def = catalog?.find((r) => r.key === key);
  const { data: h } = useHierarchy();
  const p = (k: string) => params.get(k) ?? '';
  const set = (patch: Record<string, string | null>) => { const n = new URLSearchParams(params); for (const [k, v] of Object.entries(patch)) { if (v) n.set(k, v); else n.delete(k); } setParams(n, { replace: true }); };
  const has = (name: string) => !!def?.params.some((x) => x.name === name);
  // Budget against actual (0.20.0) opens on this year to date; the others on the last 12 months.
  const defaultPreset = key === 'budget-vs-actual' ? 'ytd' : 'last12';
  const preset = p('preset') || (p('from') ? '' : defaultPreset);
  const [from, to] = preset ? PRESETS.find((x) => x.key === preset)!.range(localToday(me?.tenant.settings.timeZone)) : [p('from'), p('to')];
  const groupParam = def?.params.find((x) => x.name === 'groupBy');
  const daysParam = def?.params.find((x) => x.name === 'days');
  // 0.14.0: one asset (with its components) and a year.
  const assetParam = def?.params.find((x) => x.type === 'asset');
  const yearParam = def?.params.find((x) => x.type === 'year');
  const boolParam = def?.params.find((x) => x.type === 'bool');
  const costCentreParam = def?.params.find((x) => x.type === 'costCentre');
  const groupParam2 = def?.params.find((x) => x.type === 'assetGroup');
  const { data: assetGroups } = useAssetGroups(!!groupParam2);
  const q = { from: has('range') ? from : undefined, to: has('range') ? to : undefined, siteId: has('siteId') ? p('siteId') || undefined : undefined, groupBy: p('groupBy') || (groupParam?.default as string | undefined), days: p('days') || (daysParam?.default as number | undefined),
    assetId: assetParam ? p('assetId') || undefined : undefined, year: yearParam ? p('year') || String(dayjs().year()) : undefined,
    components: boolParam ? p('components') || undefined : undefined, costCentreId: costCentreParam ? p('costCentreId') || undefined : undefined, assetGroupId: groupParam2 ? p('assetGroupId') || undefined : undefined };
  const needsAsset = !!assetParam && !q.assetId;
  // 0.36.0: the columns shown (null = all), kept in the address as ?cols=a,b, and "Save as…".
  const chosenCols = p('cols') ? p('cols').split(',').filter(Boolean) : null;
  const [saving, setSaving] = useState(false);
  const { data: centres } = useCostCentres();
  const { data: chosenAsset } = useQuery({ queryKey: ['asset', q.assetId], queryFn: () => get<AssetDetail>(`/assets/${q.assetId}`), enabled: !!q.assetId });
  // 0.29.5: site and asset stay linked (picking an asset fills the site); a report shows only the boxes it takes.
  const place = usePlaceFields({
    mode: 'filter', withLocation: false, assetLabel: t('wo.asset'), value: reportPlaceValue(has('siteId'), p('siteId') || null, q.assetId ?? null),
    onChange: (v) => set(reportPlacePatch(has('siteId'), v)),
    initialAsset: chosenAsset && q.assetId ? { id: q.assetId, assetNumber: chosenAsset.assetNumber, name: chosenAsset.name, siteId: chosenAsset.siteId, locationId: chosenAsset.locationId ?? null } : null,
  });
  const { data, isFetching, error } = useQuery({ queryKey: ['report', key, q], queryFn: () => get<ReportResult>(`/reports/${key}`, q), enabled: !!def && !needsAsset, placeholderData: (prev) => (prev?.key === key ? prev : undefined) });
  const NONE: DataTableSortStatus<Record<string, unknown>> = { columnAccessor: '__none', direction: 'asc' };
  const [sort, setSort] = useState<DataTableSortStatus<Record<string, unknown>>>(NONE);
  const fmt = (v: unknown, type: ReportColumnType) => {
    if (v === null || v === undefined || v === '') return '—';
    switch (type) {
      case 'currency': return fmtPrice(Number(v), currency, Math.abs(Number(v)) >= 1000 || Number(v) === 0 ? 0 : 2);
      case 'percent': return `${fmtNumber(Number(v))}%`;
      case 'hours': return fmtNumber(Math.round(Number(v) * 10) / 10);
      case 'number': return fmtNumber(Number(v));
      case 'date': return fmtDate(String(v));
      case 'datetime': return fmtDateTime(String(v));
      case 'plan': return planText(v as PlanCell, t);
      default: return String(v);
    }
  };
  const rows = useMemo(() => {
    const list = [...(data?.rows ?? [])];
    if (sort.columnAccessor !== '__none') list.sort((a, b) => {
      const x = a[sort.columnAccessor as string], y = b[sort.columnAccessor as string];
      const c = typeof x === 'number' && typeof y === 'number' ? x - y : String(x ?? '').localeCompare(String(y ?? ''), undefined, { numeric: true });
      return sort.direction === 'asc' ? c : -c;
    });
    return list;
  }, [data, sort]);
  const tree = isTree(data?.rows ?? []);
  const shown = data ? shownColumns(data.columns, chosenCols) : [];
  const chartHidden = !!data?.chart && !(shown.some((c) => c.key === data.chart!.x) && data.chart.series.every((s) => shown.some((c) => c.key === s)));
  const exportCsv = () => data && downloadCsv(`${data.key}-${dayjs().format('YYYYMMDD')}.csv`,
    [shown.map((c) => c.label), ...data.rows.map((r) => shown.map((c) => (c.type === 'plan' ? planText(r[c.key] as PlanCell, t) : r[c.key] as string | number | null)))]);
  const narrow = useMediaQuery('(max-width: 48em)');
  const axisW = narrow ? 110 : 240;
  const clip = (v: string) => { const max = narrow ? 14 : 34; return v.length > max ? `${v.slice(0, max - 1)}…` : v; };
  const { dir } = useDirection();
  // Single-line category labels (Recharts would otherwise wrap long names onto several lines).
  const AxisTick = ({ x, y, payload }: { x: number; y: number; payload: { value: unknown } }) => (
    <text x={x} y={y} dy={4} textAnchor={dir === 'rtl' ? 'start' : 'end'} fontSize={12} fill="var(--mantine-color-dimmed)"><title>{String(payload.value)}</title>{clip(String(payload.value))}</text>
  );
  const chartRows = treeRows(data?.rows ?? []).slice(0, data?.chart?.type === 'donut' ? 200 : 15);
  const monthAxis = data?.chart?.x === 'month' || (data?.chart?.x === 'group' && q.groupBy === 'month');
  const barColors = chartSeries(data?.chart?.series.length ?? 0);
  const ch = data?.chart;
  const slices = ch?.type === 'donut' ? groupSlices(chartRows.map((r) => ({ name: String(r[ch.x]), value: Number(r[ch.series[0]] ?? 0) })), t('rep.other')) : [];
  const horizontalBars = chartRows.length > 6 && !monthAxis;
  const axes = useChartAxes({ yAxisProps: horizontalBars ? { width: axisW, interval: 0, tick: AxisTick } : undefined });
  const label = (k: string) => data?.columns.find((c) => c.key === k)?.label ?? k;
  const chartFmt = (v: number) => (data?.columns.find((c) => data.chart?.series.includes(c.key))?.type === 'currency' ? fmtPrice(v, currency, 0) : fmtNumber(v));

  if (catalog && !def) return <Alert color="red">{t('rep.notFound')}</Alert>;
  return (
    <>
      <PageHeader crumbs={[{ label: t('rep.title'), to: '/reports' }, { label: def?.title ?? '…' }]} title={def?.title ?? '…'} subtitle={data?.subtitle ?? def?.description}
        actions={<>{data && <ReportColumnPicker columns={data.columns} chosen={chosenCols} onChange={(c) => set({ cols: c ? c.join(',') : null })} />}
          <Button variant="default" leftSection={<IconDeviceFloppy size={16} />} onClick={() => setSaving(true)} disabled={!data || needsAsset}>{t('rep.saved.saveAs')}</Button>
          <Button variant="default" leftSection={<IconPrinter size={16} />} onClick={() => window.print()} disabled={!data}>{t('rep.printPdf')}</Button>
          <Button variant="default" leftSection={<IconDownload size={16} />} onClick={exportCsv} disabled={!data?.rows.length}>{t('common.export')}</Button></>} />
      {data && (
        <SaveReportModal opened={saving} onClose={() => setSaving(false)} reportKey={key} columns={chosenCols ? shownColumns(data.columns, chosenCols).map((c) => c.key) : null} total={data.columns.length} canShare={can(P.dashboardsManage)}
          choices={choicesFromView({ hasRange: has('range'), preset, from, to, siteId: has('siteId') ? p('siteId') : '', groupBy: q.groupBy, days: q.days, assetId: q.assetId, year: p('year'),
            components: q.components, costCentreId: q.costCentreId, assetGroupId: q.assetGroupId })} />
      )}
      {def && (def.params.length > 0) && (
        <Card p="sm" mb="md" className="no-print">
          <Group gap="xs" wrap="wrap" align="flex-end">
            {has('range') && <>
              <Select label={t('rep.period')} w={180} value={preset || 'custom'} onChange={(v) => v === 'custom' ? set({ preset: null, from, to }) : set({ preset: v === defaultPreset ? null : v, from: null, to: null })}
                data={[...PRESETS.map((x) => ({ value: x.key, label: t(`rep.presets.${x.key}`) })), { value: 'custom', label: t('rep.presets.custom') }]} allowDeselect={false} />
              <DatePickerInput type="range" label={t('rep.dates')} w={260} valueFormat="DD MMM YYYY" value={[from || null, to || null]}
                onChange={([a, b]) => { if (a && b) set({ preset: null, from: dayjs(a).format('YYYY-MM-DD'), to: dayjs(b).format('YYYY-MM-DD') }); }} />
            </>}
            {has('siteId') && <Box w={200}>{place.site}</Box>}
            {groupParam2 && <Select label={t('assetGroups.one')} placeholder={t('common.all')} w={220} clearable searchable
              data={groupData(assetGroups, null, q.assetGroupId ?? null)} value={q.assetGroupId ?? null} onChange={(v) => set({ assetGroupId: v })} />}
            {costCentreParam && <CostCentrePicker w={240} placeholder={t('common.all')} value={q.costCentreId ?? null} onChange={(v) => set({ costCentreId: v })}
              title={t('costCentres.withChildren')} />}
            {groupParam && <Select label={t('rep.groupBy')} w={180} allowDeselect={false} data={groupParam.options ?? []} value={q.groupBy ?? null} onChange={(v) => { setSort(NONE); set({ groupBy: v }); }} />}
            {assetParam && place.asset}
            {boolParam && <Switch label={t('rep.withComponents')} checked={q.components === 'true'} onChange={(e) => set({ components: e.currentTarget.checked ? 'true' : null })} mb={8} />}
            {yearParam && <NumberInput label={t('rep.year')} w={120} min={2000} max={2100} value={Number(q.year)} onChange={(v) => set({ year: v ? String(v) : null })} />}
            {daysParam && <NumberInput label={t('rep.idleDays')} w={140} min={1} max={3650} value={Number(q.days)} onChange={(v) => set({ days: v ? String(v) : null })} />}
          </Group>
        </Card>
      )}
      {error && <Alert color="red" mb="md">{(error as Error).message}</Alert>}
      {needsAsset && <Alert color="gray" variant="light" mb="md">{t('rep.chooseAsset')}</Alert>}
      {!data && isFetching && <Center h={240}><Loader /></Center>}
      {data && !needsAsset && (
        <Stack style={{ opacity: isFetching ? 0.6 : 1, transition: 'opacity 120ms' }}>
          {/* Printing (0.14.0): A4 landscape, with the logo, the filters chosen and who printed it; "Save as PDF" in the print dialog makes the PDF. */}
          <style media="print">{'@page { size: A4 landscape; margin: 12mm; }'}</style>
          <div className="print-only"><PrintHeader title={data.title}
            lines={[...(data.subtitle ? [data.subtitle] : []), ...printFilters(def!, q, { site: h?.sites.find((s) => s.id === q.siteId)?.name,
              asset: chosenAsset ? `${chosenAsset.assetNumber} · ${chosenAsset.name}` : undefined,
              costCentre: (centres ?? []).find((c) => c.id === q.costCentreId)?.path, assetGroup: assetGroups?.find((g) => g.id === q.assetGroupId)?.name }, t)]} /></div>
          <ReportKpis summary={data.summary} fmt={fmt} />
          {/* 0.31.0: the per-bar Flagged column counts the bar's breakdowns; "Flagged, still to check" counts all work finished in the period. */}
          {data.key === 'failure-pareto' && data.columns.some((c) => c.key === 'flagged') && <Text fz="xs" c="dimmed">{t('codeCheck.paretoHelp')}</Text>}
          {data.chart && !chartHidden && chartRows.length > 0 && (
            <Card>
              {data.chart.type === 'donut'
                ? <Group justify="center" gap="xl" wrap="wrap">
                    <DonutChart size={220} thickness={34} withTooltip valueFormatter={chartFmt}
                      data={slices.map((r, i) => ({ name: r.name, value: r.value, color: sliceColor(i) }))} />
                    <Stack gap={4}>{slices.map((r, i) => <Group key={i} gap={8} wrap="nowrap"><span style={{ width: 10, height: 10, borderRadius: 5, background: sliceColor(i) }} /><Text fz="sm">{r.name}</Text><Text fz="sm" c="dimmed">{fmt(r.value, 'currency')}</Text></Group>)}</Stack>
                  </Group>
                : <BarChart h={Math.min(420, Math.max(220, chartRows.length * (data.chart.x === 'month' || data.chart.x === 'group' && q.groupBy === 'month' ? 0 : 28) + 60))}
                    data={data.chart.series.length === 1 ? chartRows.map((r) => (isCurrentPeriod(r[data.chart!.x]) ? { ...r, color: CHART_HIGHLIGHT } : r)) : chartRows}
                    dataKey={data.chart.x} type={data.chart.stacked ? 'stacked' : 'default'} withLegend={data.chart.series.length > 1} valueFormatter={chartFmt}
                    orientation={chartRows.length > 6 && !(data.chart.x === 'month' || (data.chart.x === 'group' && q.groupBy === 'month')) ? 'vertical' : 'horizontal'}
                    {...axes} {...chartTheme}
                    series={data.chart.series.map((s, i) => ({ name: s, label: label(s), color: barColors[i] }))} />}
            </Card>
          )}
          <Card p={0}>
            <DataTable<Record<string, unknown>>
              minHeight={rows.length ? undefined : 160} withTableBorder={false} striped highlightOnHover verticalSpacing="xs" records={rows} idAccessor={(r) => JSON.stringify(r)}
              noRecordsText={t('rep.noData')} sortStatus={sort} onSortStatusChange={setSort}
              columns={shown.map((c, i) => ({
                accessor: c.key, title: c.label, sortable: !tree, textAlign: c.type === 'text' || c.type === 'date' || c.type === 'plan' ? 'left' as const : 'right' as const, noWrap: c.type !== 'text',
                render: (r: Record<string, unknown>) => {
                  if (c.type === 'plan') return <PlanCellView cell={r[c.key] as PlanCell | null} />;
                  const v = fmt(r[c.key], c.type);
                  const to = i === 0 ? rowLink(r, key) : null;
                  // A tree report (0.14.0): the first column is indented by level, the upper levels in bold.
                  if (i === 0 && typeof r.level === 'number') {
                    const style = { paddingInlineStart: Number(r.level) * 20, fontWeight: r.level === 0 ? 700 : r.level === 1 ? 600 : 400 };
                    return to ? <Anchor component={Link} to={to} fz="sm" style={style}>{v}</Anchor> : <Text fz="sm" style={style}>{v}</Text>;
                  }
                  if (to) return <Anchor component={Link} to={to} fz="sm">{v}</Anchor>;
                  if (c.key === 'status' && typeof r[c.key] === 'string') return <StatusChip tone={STATUS_TONE[statusColor(r)]} label={v} />;
                  return <Text fz="sm" c={c.key === 'daysLate' && r[c.key] ? 'var(--cmx-stopped-fg)' : undefined} fw={c.key === 'total' ? 600 : undefined}>{v}</Text>;
                },
              }))}
            />
          </Card>
          <Text fz="xs" c="dimmed" ta="end">{t('rep.generated', { date: dayjs().format('DD MMM YYYY HH:mm') })} · {t('common.recordsCount', { count: data.rows.length })}</Text>
        </Stack>
      )}
    </>
  );
}

const PLAN_COLORS: Record<(typeof PLAN_PARTS)[number], string> = { done: 'green', late: 'orange', missed: 'red', cancelled: 'gray', planned: 'gray' };

/** A month of the PM annual plan (0.14.0): small coloured counts, with the counts in words for screen readers. */
function PlanCellView({ cell }: { cell: PlanCell | null }) {
  const { t } = useTranslation();
  if (!cell || PLAN_PARTS.every((k) => cell[k] === 0)) return null;
  return (
    <Group gap={2} wrap="nowrap" aria-label={planText(cell, t)} title={planText(cell, t)}>
      {PLAN_PARTS.filter((k) => cell[k] > 0).map((k) => <Badge key={k} size="xs" variant={k === 'planned' ? 'outline' : 'filled'} color={PLAN_COLORS[k]}>{cell[k]}</Badge>)}
    </Group>
  );
}

