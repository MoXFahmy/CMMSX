import { useMemo, useState } from 'react';
import { Box, Button, Card, Center, Group, Loader, NumberInput, Select, SimpleGrid, Stack, Switch, Text, TextInput, ThemeIcon, Title, Alert } from '@mantine/core';
import { DatePickerInput } from '@mantine/dates';
import { useQuery } from '@tanstack/react-query';
import { Link, useParams, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable, type DataTableSortStatus } from 'mantine-datatable';
import dayjs from 'dayjs';
import { IconAlertTriangle, IconBox, IconChartBar, IconChartLine, IconCoin, IconDeviceFloppy, IconDownload, IconMailForward, IconPackage, IconPrinter, IconSearch, IconShieldLock, IconShoppingCart, IconTool, IconUsers } from '@tabler/icons-react';
import { get } from '@/api/client';
import type { AssetDetail, Category, Lookup, ReportDef, ReportResult } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { pick } from '@/components/bilingual';
import { useHierarchy } from '@/components/LocationPicker';
import { usePlaceFields } from '@/components/place/usePlaceFields';
import { reportPlacePatch, reportPlaceValue } from './reportPlace';
import { CostCentrePicker, useCostCentres } from '@/components/CostCentrePicker';
import { PrintHeader } from '@/components/PrintHeader';
import { printFilters } from './printFilters';
import { isTree, planText, type PlanCell } from './reportCells';
import { ReportKpis } from './ReportKpis';
import { ReportCell } from './ReportCell';
import { chartRowsOf, ReportChart } from './ReportChart';
import { useReportFmt } from './reportFmt';
import { localToday, PRESETS } from './presets';
import { downloadCsv } from '../inventory/InventoryPage';
import { groupData, useAssetGroups } from '@/components/ReferencePickers';
import { ReportColumnPicker } from './ReportColumnPicker';
import { SaveReportModal } from './SaveReportModal';
import { SavedReportsSection } from './SavedReportsSection';
import { choicesFromView, shownColumns } from './savedReports';
import { choiceSelect, showEndedArg, showEndedTicked } from '../people/qualifications';
import { helpFirst } from '@/help/shell/anchor';

const CATEGORY_ICON: Record<string, typeof IconTool> = { Work: IconTool, Reliability: IconAlertTriangle, Costs: IconCoin, Assets: IconBox, Inventory: IconPackage, Purchasing: IconShoppingCart, Safety: IconShieldLock, People: IconUsers };

export function ReportsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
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
          <Button data-help="rep.list.kpis" component={Link} to="/reports/kpis" variant="default" leftSection={<IconChartLine size={16} />}>{t('rep.kpis.link')}</Button>
          {(can(P.dashboardsManage) || can(P.settingsManage)) && (
            <Button data-help="rep.list.schedules" component={Link} to="/reports/schedules" variant="default" leftSection={<IconMailForward size={16} />}>{t('rep.schedule.link')}</Button>
          )}
          <TextInput data-help="rep.list.find" placeholder={t('rep.find')} leftSection={<IconSearch size={16} />} value={filter} onChange={(e) => setFilter(e.currentTarget.value)} w={240} />
        </>} />
      {isLoading && <Center h={200}><Loader /></Center>}
      <Stack gap="xl">
        <SavedReportsSection filter={filter} />
        {groups.map(([cat, reports], gi) => {
          const Icon = CATEGORY_ICON[cat] ?? IconChartBar;
          return (
            <div key={cat}>
              <Group gap="xs" mb="sm"><ThemeIcon variant="light" color="action" size="md"><Icon size={16} /></ThemeIcon><Title order={4}>{t(`rep.cat.${cat}`)}</Title></Group>
              <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }}>
                {reports.map((r, ri) => (
                  <Card key={r.key} {...helpFirst(gi === 0 ? ri : 1, 'rep.list.first')} component={Link} to={`/reports/${r.key}`} className="hover-card" padding="lg">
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
  const boolParam = def?.params.find((x) => x.type === 'bool' && x.name !== 'showEnded');
  // 0.41.0 (Expiring qualifications): "Show ended" is ticked unless the address says 'false' (the report's own default is to show them), and a trade.
  const showEndedParam = def?.params.find((x) => x.name === 'showEnded');
  const tradeParam = def?.params.find((x) => x.type === 'trade');
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades'), enabled: !!tradeParam });
  const costCentreParam = def?.params.find((x) => x.type === 'costCentre');
  const groupParam2 = def?.params.find((x) => x.type === 'assetGroup');
  const { data: assetGroups } = useAssetGroups(!!groupParam2);
  // 0.39.0: an asset category (the failure modes report).
  const categoryParam = def?.params.find((x) => x.type === 'category');
  const { data: categories } = useQuery({ queryKey: ['categories'], queryFn: () => get<Category[]>('/asset-categories'), enabled: !!categoryParam });
  const q = { from: has('range') ? from : undefined, to: has('range') ? to : undefined, siteId: has('siteId') ? p('siteId') || undefined : undefined, groupBy: p('groupBy') || (groupParam?.default as string | undefined), days: p('days') || (daysParam?.default as number | string | undefined),
    assetId: assetParam ? p('assetId') || undefined : undefined, year: yearParam ? p('year') || String(dayjs().year()) : undefined,
    components: boolParam ? p('components') || undefined : undefined, costCentreId: costCentreParam ? p('costCentreId') || undefined : undefined, assetGroupId: groupParam2 ? p('assetGroupId') || undefined : undefined,
    categoryId: categoryParam ? p('categoryId') || undefined : undefined,
    tradeId: tradeParam ? p('tradeId') || undefined : undefined, showEnded: showEndedParam ? showEndedArg(showEndedTicked(p('showEnded'))) : undefined };
  const chosenCategory = categories?.find((c) => c.id === q.categoryId);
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
  const fmt = useReportFmt();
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

  if (catalog && !def) return <Alert color="red">{t('rep.notFound')}</Alert>;
  return (
    <>
      <PageHeader crumbs={[{ label: t('rep.title'), to: '/reports' }, { label: def?.title ?? '…' }]} title={def?.title ?? '…'} subtitle={data?.subtitle ?? def?.description}
        actions={<>{data && <ReportColumnPicker columns={data.columns} chosen={chosenCols} onChange={(c) => set({ cols: c ? c.join(',') : null })} />}
          <Button data-help="rep.run.save" variant="default" leftSection={<IconDeviceFloppy size={16} />} onClick={() => setSaving(true)} disabled={!data || needsAsset}>{t('rep.saved.saveAs')}</Button>
          <Button data-help="rep.run.print" variant="default" leftSection={<IconPrinter size={16} />} onClick={() => window.print()} disabled={!data}>{t('rep.printPdf')}</Button>
          <Button data-help="rep.run.export" variant="default" leftSection={<IconDownload size={16} />} onClick={exportCsv} disabled={!data?.rows.length}>{t('common.export')}</Button></>} />
      {data && (
        <SaveReportModal opened={saving} onClose={() => setSaving(false)} reportKey={key} columns={chosenCols ? shownColumns(data.columns, chosenCols).map((c) => c.key) : null} total={data.columns.length} canShare={can(P.dashboardsManage)}
          choices={choicesFromView({ hasRange: has('range'), preset, from, to, siteId: has('siteId') ? p('siteId') : '', groupBy: q.groupBy, days: q.days, assetId: q.assetId, year: p('year'),
            components: q.components, costCentreId: q.costCentreId, assetGroupId: q.assetGroupId, categoryId: q.categoryId, tradeId: q.tradeId, showEnded: q.showEnded })} />
      )}
      {def && (def.params.length > 0) && (
        <Card data-help="rep.run.filters" p="sm" mb="md" className="no-print">
          <Group gap="xs" wrap="wrap" align="flex-end">
            {has('range') && <>
              <Select data-help="rep.run.period" label={t('rep.period')} w={180} value={preset || 'custom'} onChange={(v) => v === 'custom' ? set({ preset: null, from, to }) : set({ preset: v === defaultPreset ? null : v, from: null, to: null })}
                data={[...PRESETS.map((x) => ({ value: x.key, label: t(`rep.presets.${x.key}`) })), { value: 'custom', label: t('rep.presets.custom') }]} allowDeselect={false} />
              <DatePickerInput type="range" label={t('rep.dates')} w={260} valueFormat="DD MMM YYYY" value={[from || null, to || null]}
                onChange={([a, b]) => { if (a && b) set({ preset: null, from: dayjs(a).format('YYYY-MM-DD'), to: dayjs(b).format('YYYY-MM-DD') }); }} />
            </>}
            {has('siteId') && <Box w={200}>{place.site}</Box>}
            {groupParam2 && <Select label={t('assetGroups.one')} placeholder={t('common.all')} w={220} clearable searchable
              data={groupData(assetGroups, null, q.assetGroupId ?? null)} value={q.assetGroupId ?? null} onChange={(v) => set({ assetGroupId: v })} />}
            {categoryParam && <Select label={t('assets.category')} placeholder={t('common.all')} w={220} clearable searchable
              data={(categories ?? []).filter((c) => c.isActive || c.id === q.categoryId).map((c) => ({ value: c.id, label: pick(c.name, c.nameAr) }))} value={q.categoryId ?? null} onChange={(v) => set({ categoryId: v })} />}
            {costCentreParam && <CostCentrePicker w={240} placeholder={t('common.all')} value={q.costCentreId ?? null} onChange={(v) => set({ costCentreId: v })}
              title={t('costCentres.withChildren')} />}
            {groupParam && <Select label={t('rep.groupBy')} w={180} allowDeselect={false} data={groupParam.options ?? []} value={q.groupBy ?? null} onChange={(v) => { setSort(NONE); set({ groupBy: v }); }} />}
            {assetParam && place.asset}
            {tradeParam && <Select label={t('rep.trade')} placeholder={t('common.all')} w={200} clearable searchable
              data={(trades ?? []).filter((x) => x.isActive || x.id === q.tradeId).map((x) => ({ value: x.id, label: x.name }))} value={q.tradeId ?? null} onChange={(v) => set({ tradeId: v })} />}
            {boolParam && <Switch label={t('rep.withComponents')} checked={q.components === 'true'} onChange={(e) => set({ components: e.currentTarget.checked ? 'true' : null })} mb={8} />}
            {yearParam && <NumberInput label={t('rep.year')} w={120} min={2000} max={2100} value={Number(q.year)} onChange={(v) => set({ year: v ? String(v) : null })} />}
            {daysParam?.type === 'select' && <Select label={t('rep.endsWithin')} w={160} allowDeselect={false}
              data={choiceSelect(daysParam, q.days === undefined ? null : String(q.days)).data.map((o) => ({ value: o.value, label: t('rep.daysN', { n: o.value }) }))}
              value={choiceSelect(daysParam, q.days === undefined ? null : String(q.days)).value} onChange={(v) => set({ days: v === String(daysParam.default) ? null : v })} />}
            {showEndedParam && <Switch label={t('rep.showEnded')} checked={showEndedTicked(p('showEnded'))} onChange={(e) => set({ showEnded: e.currentTarget.checked ? null : 'false' })} mb={8} />}
            {daysParam && daysParam.type !== 'select' && <NumberInput label={t('rep.idleDays')} w={140} min={1} max={3650} value={Number(q.days)} onChange={(v) => set({ days: v ? String(v) : null })} />}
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
              costCentre: (centres ?? []).find((c) => c.id === q.costCentreId)?.path, assetGroup: assetGroups?.find((g) => g.id === q.assetGroupId)?.name, category: chosenCategory ? pick(chosenCategory.name, chosenCategory.nameAr) : undefined,
              trade: trades?.find((x) => x.id === q.tradeId)?.name }, t)]} /></div>
          <ReportKpis summary={data.summary} fmt={fmt} />
          {/* 0.31.0: the per-bar Flagged column counts the bar's breakdowns; "Flagged, still to check" counts all work finished in the period. */}
          {data.key === 'failure-pareto' && data.columns.some((c) => c.key === 'flagged') && <Text fz="xs" c="dimmed">{t('codeCheck.paretoHelp')}</Text>}
          {data.chart && !chartHidden && chartRowsOf(data).length > 0 && (
            <Card>
              <ReportChart data={data} groupBy={q.groupBy} />
            </Card>
          )}
          <Card data-help="rep.run.table" p={0}>
            <DataTable<Record<string, unknown>>
              minHeight={rows.length ? undefined : 160} withTableBorder={false} striped highlightOnHover verticalSpacing="xs" records={rows} idAccessor={(r) => JSON.stringify(r)}
              noRecordsText={t('rep.noData')} sortStatus={sort} onSortStatusChange={setSort}
              columns={shown.map((c, i) => ({
                accessor: c.key, title: c.label, sortable: !tree, textAlign: c.type === 'text' || c.type === 'date' || c.type === 'plan' ? 'left' as const : 'right' as const, noWrap: c.type !== 'text',
                render: (r: Record<string, unknown>) => <ReportCell row={r} column={c} index={i} reportKey={key} fmt={fmt} />,
              }))}
            />
          </Card>
          <Text fz="xs" c="dimmed" ta="end">{t('rep.generated', { date: dayjs().format('DD MMM YYYY HH:mm') })} · {t('common.recordsCount', { count: data.rows.length })}</Text>
        </Stack>
      )}
    </>
  );
}
