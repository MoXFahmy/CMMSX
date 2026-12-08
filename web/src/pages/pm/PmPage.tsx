import { useEffect, useMemo, useState } from 'react';
import { StoppedBadge } from '@/components/AccessWindowsEditor';
import { Alert, Anchor, Badge, Box, Button, Card, Checkbox, Drawer, Group, Modal, NumberInput, Select, SimpleGrid, Stack, Switch, Table, Tabs, Text, TextInput, Title } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import dayjs from 'dayjs';
import { IconCalendarPlus, IconGauge, IconPlus, IconSearch } from '@tabler/icons-react';
import { ApiError, get, post, put } from '@/api/client';
import type { AssetDetail, ForecastItem, MeterItem, MeterReadingItem, Paged, PmRunResult, PmScheduleListItem, PmTaskListItem } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { AssetPicker } from '@/components/AssetPicker';
import { useHierarchy } from '@/components/LocationPicker';
import { usePlaceFields } from '@/components/place/usePlaceFields';
import { generateNow } from './generateNow';
import { CalendarsTab } from './CalendarsTab';
import { MeasurementPointsTab } from './MeasurementPointsTab';
import { ReviewTab } from './ReviewTab';
import { fmtDate, fmtDateTime, fmtMoney, fmtNumber, handleFormError, notifyError, notifySuccess, toIsoDate } from '@/components/utils';
import { BulkBar, FilterChips, ListTools, showBulkResult, useListColumns, useListParams, type BulkResult, type FilterDef, type ListColumn } from '@/components/list';
import { apiQuery } from '@/components/list/apiQueries';
import { TranslateButton } from '@/components/TranslateButton';
import { ActiveChip } from '@/components/ActiveChip';
import { StatusChip } from '@/components/StatusChip';
import { helpFirst } from '@/help/shell/anchor';

const TABS = ['schedules', 'tasks', 'calendars', 'points', 'generate', 'forecast', 'review', 'meters'] as const;

export function PmPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { tab = 'schedules' } = useParams();
  const navigate = useNavigate();
  const current = (TABS as readonly string[]).includes(tab) ? tab : 'schedules';
  return (
    <>
      <PageHeader title={t('pm.title')} subtitle={t('pm.subtitle')}
        actions={can(P.pmManage) && current === 'schedules' && <Group gap="xs"><TranslateButton list="pm-schedules" refresh={[['pm-schedules']]} /><Button data-help="pm.schedules.new" leftSection={<IconPlus size={16} />} component={Link} to="/pm/schedules/new">{t('pm.newSchedule')}</Button></Group>} />
      <Tabs value={current} onChange={(v) => navigate(`/pm/${v}`)} keepMounted={false}>
        <Tabs.List data-help="pm.tabs" mb="lg">{TABS.filter((x) => (x !== 'generate' || can(P.pmGenerate)) && (x !== 'review' || can(P.pmView))).map((x) => <Tabs.Tab key={x} value={x}>{t(`pm.${x}`)}</Tabs.Tab>)}</Tabs.List>
        <Tabs.Panel value="schedules"><SchedulesTab /></Tabs.Panel>
        <Tabs.Panel value="tasks"><TasksTab /></Tabs.Panel>
        <Tabs.Panel value="calendars"><CalendarsTab /></Tabs.Panel>
        <Tabs.Panel value="points"><MeasurementPointsTab /></Tabs.Panel>
        <Tabs.Panel value="generate"><GenerateTab /></Tabs.Panel>
        <Tabs.Panel value="forecast"><ForecastTab /></Tabs.Panel>
        <Tabs.Panel value="review"><ReviewTab /></Tabs.Panel>
        <Tabs.Panel value="meters"><MetersTab /></Tabs.Panel>
      </Tabs>
    </>
  );
}

function SchedulesTab() {
  const { t } = useTranslation();
  const { terms, can } = useAuth();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const lp = useListParams<PmScheduleListItem>({ sort: 'nextDueDate', dir: 'asc' });
  const { p, set } = lp;
  const { data: h } = useHierarchy();
  const { data: filterAsset } = useQuery({ queryKey: ['asset', p('assetId')], queryFn: () => get<AssetDetail>(`/assets/${p('assetId')}`), enabled: !!p('assetId') });
  // 0.29.5: site, location and asset stay linked; one URL update for all three.
  const place = usePlaceFields({
    mode: 'filter', value: { siteId: p('siteId') || null, locationId: p('locationId') || null, assetId: p('assetId') || null },
    onChange: (v) => set({ siteId: v.siteId, locationId: v.locationId, assetId: v.assetId }),
    initialAsset: filterAsset && p('assetId') ? { id: p('assetId'), assetNumber: filterAsset.assetNumber, name: filterAsset.name, siteId: filterAsset.siteId, locationId: filterAsset.locationId ?? null } : null,
  });
  const listQuery = apiQuery('pm-schedules', lp.params, can);
  const { data, isFetching } = useQuery({
    queryKey: ['pm-schedules', listQuery, lp.page, lp.pageSize], placeholderData: (prev) => prev,
    queryFn: () => get<Paged<PmScheduleListItem>>('/pm-schedules', { ...listQuery, page: lp.page, pageSize: lp.pageSize }),
  });
  const allColumns: ListColumn<PmScheduleListItem>[] = [
          { accessor: 'code', title: t('pm.code'), sortable: true, noWrap: true, render: (s, i) => <Text {...helpFirst(i, 'pm.schedules.first')} fw={600} fz="sm" c={s.isActive ? 'action' : 'dimmed'}>{s.code}</Text> },
          { accessor: 'name', title: t('common.name'), sortable: true, width: 260, export: [{ key: 'name' }, { key: 'taskCode', title: t('pm.task') }, { key: 'taskName', title: `${t('pm.task')} · ${t('common.name')}` }], render: (s) => <Stack gap={0}><Group gap={4} wrap="nowrap"><Text fz="sm" lineClamp={1}>{s.name}</Text><StoppedBadge show={s.onlyWhenStopped} size="xs" /></Group><Text fz="xs" c="dimmed" lineClamp={1}>{s.taskCode} · {s.taskName}{s.multipleTasks > 0 && ` +${s.multipleTasks}`}</Text></Stack> },
          { accessor: 'asset', title: t('pm.target'), sortable: true, width: 220, export: [{ key: 'assetNumber' }, { key: 'assetName', title: `${t('pm.target')} · ${t('common.name')}` }, { key: 'locationName', title: terms.location }, { key: 'assetCount', title: t('pm.assetsInRound') }], render: (s) => <Stack gap={0}><Text fz="sm" lineClamp={1}>{s.assetCount > 0 ? t('pm.assetCount', { count: s.assetCount }) : s.assetNumber ?? s.locationName}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{s.assetCount > 0 ? s.locationName ?? s.siteName : s.assetName ?? s.siteName}</Text></Stack> },
          { accessor: 'schedule', title: t('pm.schedule'), export: [{ key: 'schedule' }, { key: 'type', title: t('pm.typeLabel') }], render: (s) => <Stack gap={0}><Text fz="sm">{s.schedule}{s.type === 'Meter' && s.meterUnit ? ` ${s.meterUnit}` : ''}</Text><Text fz="xs" c="dimmed">{t(`pm.types.${s.type}`)}</Text></Stack> },
          { accessor: 'nextDueDate', title: t('pm.nextDue'), sortable: true, noWrap: true, export: [{ key: 'nextDueDate' }, { key: 'nextDueReading', title: t('pm.nextDueReading') }], render: (s) => (
            <Stack gap={2}>
              {s.nextDueDate ? <Text fz="sm" c={s.isOverdue ? 'red' : undefined} fw={s.isOverdue ? 600 : undefined}>{fmtDate(s.nextDueDate)}</Text> : s.basis === 'Actual' && s.openWorkOrders > 0 ? <Badge color="yellow" variant="light">{t('pm.waiting')}</Badge> : null}
              {s.type === 'Meter' && s.nextDueReading != null && <Text fz="xs" c="dimmed">@ {fmtNumber(s.nextDueReading)} {s.meterUnit} ({t('pm.current').toLowerCase()} {fmtNumber(s.meterReading)})</Text>}
            </Stack>) },
          { accessor: 'lastWorkOrderNumber', title: t('pm.lastWo'), noWrap: true, render: (s) => s.lastWorkOrderId ? <Anchor component={Link} to={`/work-orders/${s.lastWorkOrderId}`} fz="sm" onClick={(e) => e.stopPropagation()}>{s.lastWorkOrderNumber}</Anchor> : '—' },
          { accessor: 'isActive', title: t('common.status'), noWrap: true, render: (s) => <ActiveChip active={!!s.isActive} /> },
    { accessor: 'site', title: terms.site, noWrap: true, export: [{ key: 'siteName' }], render: (s) => s.siteName },
    { accessor: 'lastGeneratedAt', title: t('pm.lastGenerated'), sortable: true, noWrap: true, render: (s) => fmtDateTime(s.lastGeneratedAt) },
    { accessor: 'openWorkOrders', title: t('pm.openWorkOrders'), noWrap: true },
  ];
  const cols = useListColumns('pm-schedules', allColumns, { defaultHidden: ['site', 'lastGeneratedAt', 'openWorkOrders'] });
  const chips: FilterDef[] = [
    { keys: ['search'], label: t('common.search') },
    { keys: ['siteId'], label: terms.site, format: ([v]) => h?.sites.find((x) => x.id === v)?.name ?? '…' },
    { keys: ['locationId'], label: terms.location, format: ([v]) => h?.locations.find((l) => l.id === v)?.name ?? '…' },
    { keys: ['assetId'], label: terms.asset, format: () => (filterAsset ? `${filterAsset.assetNumber} ${filterAsset.name}` : '…') },
    { keys: ['showInactive'], label: t('pm.showing'), format: () => t('pm.activeAndPaused') },
  ];
  const canManage = can(P.pmManage);
  const [selected, setSelected] = useState<PmScheduleListItem[]>([]);
  // Ticked rows belong to the list on screen: changing its filters, tab or sort starts a new selection.
  const selectionKey = JSON.stringify(listQuery);
  useEffect(() => setSelected([]), [selectionKey]);
  const bulk = useMutation({
    mutationFn: (active: boolean) => post<BulkResult>('/pm-schedules/bulk', { ids: selected.map((x) => x.id), active }),
    onSuccess: (r) => { showBulkResult(t, r); setSelected([]); void qc.invalidateQueries({ queryKey: ['pm-schedules'] }); },
    onError: notifyError,
  });
  return (
    <>
      <Card p="sm" mb="md">
        <Group gap="xs" align="flex-end" wrap="wrap">
          <TextInput data-help="pm.schedules.search" placeholder={t('common.search')} leftSection={<IconSearch size={16} />} value={lp.search} onChange={(e) => lp.setSearch(e.currentTarget.value)} w={{ base: '100%', sm: 260 }} />
          <Box w={{ base: '100%', xs: 200 }}>{place.site}</Box>
          <Box w={{ base: '100%', xs: 220 }}>{place.location}</Box>
          <Box w={{ base: '100%', xs: 220 }}>{place.asset}</Box>
          <Switch label={t('pm.active')} checked={p('showInactive') !== 'true'} onChange={(e) => set({ showInactive: e.currentTarget.checked ? null : 'true' })} />
          <Group gap={6} ms="auto">
            <ListTools list="pm-schedules" lp={lp} cols={cols} exportPath="/pm-schedules/export" exportQuery={listQuery} total={data?.total} />
          </Group>
        </Group>
        <FilterChips defs={chips} p={p} set={set} />
      </Card>
      <BulkBar count={selected.length} onClear={() => setSelected([])}>
        <Button data-help="pm.schedules.pause" size="xs" variant="white" loading={bulk.isPending} onClick={() => bulk.mutate(false)}>{t('list.pause')}</Button>
        <Button size="xs" variant="white" loading={bulk.isPending} onClick={() => bulk.mutate(true)}>{t('list.resume')}</Button>
      </BulkBar>
      <Card p={0}>
        <DataTable<PmScheduleListItem> minHeight={240} withTableBorder={false} highlightOnHover striped verticalSpacing="xs" fetching={isFetching} records={data?.items ?? []}
          columns={cols.columns} noRecordsText={t('common.noRecords')} totalRecords={data?.total ?? 0} recordsPerPage={lp.pageSize} page={lp.page}
          onPageChange={(n) => set({ page: String(n) })} recordsPerPageOptions={[25, 50, 100]} recordsPerPageLabel={t('common.perPage')} onRecordsPerPageChange={(n) => set({ pageSize: String(n) })}
          sortStatus={lp.sort} onSortStatusChange={lp.setSort}
          selectedRecords={canManage ? selected : undefined} onSelectedRecordsChange={canManage ? setSelected : undefined}
          rowClassName={() => 'clickable-row'} onRowClick={({ record }) => navigate(`/pm/schedules/${record.id}`)}
          paginationText={({ from, to, totalRecords }) => `${from}–${to} / ${totalRecords}`} />
      </Card>
    </>
  );
}

/** PM › Work templates (0.12.0; "PM tasks" before): the list; each opens its own page. */
function TasksTab() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const { data, isFetching } = useQuery({ queryKey: ['pm-tasks'], queryFn: () => get<PmTaskListItem[]>('/pm-tasks') });
  return (
    <Card p={0}>
      <Group justify="space-between" p="md"><div><Title order={5}>{t('pm.tasks')}</Title><Text fz="sm" c="dimmed">{t('pm12.templatesHint')}</Text></div>
        <Group gap="xs"><TranslateButton list="templates" refresh={[['pm-tasks']]} />{can(P.pmManage) && <Button data-help="pm.tasks.new" size="xs" leftSection={<IconPlus size={14} />} component={Link} to="/pm/templates/new">{t('pm12.newTemplate')}</Button>}</Group></Group>
      <DataTable minHeight={160} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')} highlightOnHover rowClassName={() => 'clickable-row'} onRowClick={({ record }) => navigate(`/pm/templates/${record.id}`)}
        columns={[
          { accessor: 'code', title: t('pm.taskCode'), noWrap: true, render: (x, i) => <Text {...helpFirst(i, 'pm.tasks.first')} fw={600} fz="sm">{x.code}</Text> },
          { accessor: 'name', title: t('common.name') },
          { accessor: 'stepCount', title: t('pm.steps'), textAlign: 'right' },
          { accessor: 'estimatedHours', title: t('pm.estimatedHours'), textAlign: 'right' },
          { accessor: 'scheduleCount', title: t('pm.schedules'), textAlign: 'right' },
          { accessor: 'isActive', title: t('common.status'), render: (x) => <ActiveChip active={!!x.isActive} /> },
        ]} />
    </Card>
  );
}


function GenerateTab() {
  const { t } = useTranslation();
  const { me, terms } = useAuth();
  const qc = useQueryClient();
  const [until, setUntil] = useState<Date | null>(dayjs().add(7, 'day').toDate());
  const [siteId, setSiteId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const { data: h } = useHierarchy();
  const { data, isFetching, refetch } = useQuery({
    queryKey: ['pm-preview', toIsoDate(until), siteId], enabled: !!until,
    queryFn: () => get<PmRunResult[]>('/pm/preview', { until: toIsoDate(until), siteId }),
  });
  const due = (data ?? []).filter((r) => !r.skipped);
  const generate = async () => {
    setBusy(true);
    try {
      const r = await post<{ created: number; results: PmRunResult[] }>('/pm/generate', { until: toIsoDate(until), siteId });
      notifySuccess(t('pm.generated', { count: r.created }));
      await qc.invalidateQueries({ queryKey: ['work-orders'] }); await qc.invalidateQueries({ queryKey: ['pm-schedules'] }); await refetch();
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Stack>
      <Alert variant="light" color={me?.tenant.settings.autoGeneratePm ? 'teal' : 'gray'}>{t('pm.autoInfo', { state: t(me?.tenant.settings.autoGeneratePm ? 'pm.on' : 'pm.off') })}</Alert>
      <Card><Group align="flex-end" wrap="wrap">
        <DateInput data-help="pm.generate.until" label={t('pm.generateUntil')} value={until} onChange={(v) => setUntil(v ? new Date(v) : null)} valueFormat="DD MMM YYYY" minDate={new Date()} maxDate={dayjs().add(1, 'year').toDate()} w={200} />
        <Select label={terms.site} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId} onChange={setSiteId} clearable placeholder={t('common.all')} w={220} />
        <Button variant="default" onClick={() => refetch()} loading={isFetching}>{t('pm.viewPm')}</Button>
        <Button data-help="pm.generate.create" leftSection={<IconCalendarPlus size={16} />} disabled={due.length === 0} loading={busy} onClick={generate}>{t('pm.createWos')} ({due.length})</Button>
      </Group></Card>
      <Card data-help="pm.generate.list" p={0}>
        <Title order={5} p="md">{t('pm.previewTitle')}</Title>
        <DataTable<PmRunResult> minHeight={160} fetching={isFetching} records={data ?? []} idAccessor={(r) => `${r.scheduleId}-${r.dueDate ?? 'x'}`} noRecordsText={t('pm.nothingDue')}
          columns={[
            { accessor: 'dueDate', title: t('wo.plannedStart'), noWrap: true, render: (r) => fmtDate(r.dueDate) },
            { accessor: 'code', title: t('pm.code'), noWrap: true, render: (r) => <Anchor component={Link} to={`/pm/schedules/${r.scheduleId}`} fz="sm">{r.code}</Anchor> },
            { accessor: 'name', title: t('common.name') }, { accessor: 'taskName', title: t('pm.task') }, { accessor: 'assetNumber', title: t('wo.asset') },
            { accessor: 'skipped', title: t('common.status'), render: (r) => r.skipped ? <StatusChip tone="caution" label={r.skipped} /> : <StatusChip tone="open" label={t('pm.nextDue')} /> },
          ]} />
      </Card>
    </Stack>
  );
}

function ForecastTab() {
  const { t } = useTranslation();
  const { terms, can } = useAuth();
  const qc = useQueryClient();
  const [from, setFrom] = useState<Date | null>(new Date());
  const [to, setTo] = useState<Date | null>(dayjs().add(3, 'month').toDate());
  const [siteId, setSiteId] = useState<string | null>(null);
  const { data: h } = useHierarchy();
  const { data, isFetching } = useQuery({
    queryKey: ['pm-forecast', toIsoDate(from), toIsoDate(to), siteId], enabled: !!from && !!to,
    queryFn: () => get<ForecastItem[]>('/pm/forecast', { from: toIsoDate(from), to: toIsoDate(to), siteId }),
  });
  const weeks = useMemo(() => {
    const groups = new Map<string, ForecastItem[]>();
    for (const x of data ?? []) { const k = x.overdue ? 'overdue' : dayjs(x.date).startOf('week').add(1, 'day').format('YYYY-MM-DD'); groups.set(k, [...(groups.get(k) ?? []), x]); }
    return [...groups.entries()];
  }, [data]);
  const canGenerate = can(P.pmGenerate);
  const { me } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const total = (data ?? []).reduce((a, x) => a + x.cost, 0);
  return (
    <Stack>
      <Card data-help="pm.forecast.range"><Group align="flex-end" wrap="wrap">
        <DateInput label={t('pm.from')} value={from} onChange={(v) => setFrom(v ? new Date(v) : null)} valueFormat="DD MMM YYYY" w={180} />
        <DateInput label={t('pm.to')} value={to} onChange={(v) => setTo(v ? new Date(v) : null)} valueFormat="DD MMM YYYY" w={180} />
        <Select label={terms.site} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId} onChange={setSiteId} clearable placeholder={t('common.all')} w={220} />
        <Text c="dimmed" fz="sm">{isFetching ? t('common.loading') : `${data?.length ?? 0} ${t('pm.schedules').toLowerCase()}`}</Text>
        {!isFetching && total > 0 && <Text fz="sm" fw={600}>{t('pm.forecastCost', { cost: fmtMoney(total, currency) })}</Text>}
      </Group></Card>
      {weeks.length === 0 && !isFetching && <Card><Text c="dimmed" ta="center">{t('pm.nothingDue')}</Text></Card>}
      {weeks.map(([week, items], wi) => (
        <Card key={week} {...helpFirst(wi, 'pm.forecast.chart')} p={0}>
          <Group justify="space-between" px="md" py="xs" style={{ borderBottom: '1px solid var(--mantine-color-default-border)' }}>
            <Text fw={600} c={week === 'overdue' ? 'red' : undefined}>{week === 'overdue' ? t('pm.overdue') : `${fmtDate(week)} – ${fmtDate(dayjs(week).add(6, 'day').format('YYYY-MM-DD'))}`}</Text>
            <Badge variant="default">{items.length}</Badge>
          </Group>
          <Table verticalSpacing={6}><Table.Tbody>
            {items.map((x, i) => (
              <Table.Tr key={`${x.id}-${x.date}-${i}`}>
                <Table.Td w={120}><Text fz="sm" c={x.overdue ? 'red' : undefined}>{dayjs(x.date).format('ddd DD MMM')}</Text></Table.Td>
                <Table.Td w={120}><Anchor component={Link} to={`/pm/schedules/${x.id}`} fz="sm">{x.code}</Anchor></Table.Td>
                <Table.Td><Text fz="sm" lineClamp={1}>{x.name}</Text></Table.Td>
                <Table.Td visibleFrom="sm"><Text fz="sm" c="dimmed" lineClamp={1}>{x.taskName}</Text></Table.Td>
                <Table.Td visibleFrom="md"><Text fz="sm" c="dimmed">{x.assetNumber ?? x.siteName}</Text></Table.Td>
                <Table.Td w={110} ta="end"><Text fz="sm" c="dimmed">{x.cost ? fmtMoney(x.cost, currency) : '—'}</Text></Table.Td>
                {canGenerate && <Table.Td w={130} ta="end">{x.isNext && (
                  <Button size="compact-xs" variant="light" onClick={() => generateNow(x.id, x.date, () => Promise.all([
                    qc.invalidateQueries({ queryKey: ['pm-forecast'] }), qc.invalidateQueries({ queryKey: ['work-orders'] })]))}>{t('pm.generateNow')}</Button>
                )}</Table.Td>}
              </Table.Tr>
            ))}
          </Table.Tbody></Table>
        </Card>
      ))}
    </Stack>
  );
}

export function MetersTab({ assetId }: { assetId?: string }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const { data, isFetching } = useQuery({ queryKey: ['meters', assetId ?? 'all'], queryFn: () => get<MeterItem[]>('/meters', { assetId }) });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<MeterItem | null>(null);
  const [reading, setReading] = useState<MeterItem | null>(null);
  const form = useForm({ initialValues: { code: '', name: '', assetId: (assetId ?? null) as string | null, unit: 'h', maxDailyIncrement: '' as number | '', isActive: true, sourceMeterId: null as string | null } });
  // Meter propagation (0.12.0): any other meter with the same unit can be followed.
  const { data: allMeters } = useQuery({ queryKey: ['meters', 'all'], queryFn: () => get<MeterItem[]>('/meters'), enabled: opened });
  const open = (x: MeterItem | null) => {
    setEditing(x); form.clearErrors();
    form.setValues(x ? { code: x.code, name: x.name, assetId: x.assetId, unit: x.unit, maxDailyIncrement: x.maxDailyIncrement ?? '', isActive: x.isActive, sourceMeterId: x.sourceMeterId ?? null }
      : { code: '', name: '', assetId: assetId ?? null, unit: 'h', maxDailyIncrement: '', isActive: true, sourceMeterId: null });
    m.open();
  };
  const submit = form.onSubmit(async (v) => {
    const body = { ...v, maxDailyIncrement: v.maxDailyIncrement === '' ? null : v.maxDailyIncrement, managesSource: true };
    try { if (editing) await put(`/meters/${editing.id}`, body); else await post('/meters', body); await qc.invalidateQueries({ queryKey: ['meters'] }); m.close(); } catch (e) { handleFormError(form, e); }
  });
  return (
    <Card p={0}>
      <Group justify="space-between" p="md"><Title order={5}>{t('pm.meters')}</Title>{can(P.pmManage) && <Button data-help="pm.meters.new" size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{t('pm.newMeter')}</Button>}</Group>
      <DataTable<MeterItem> minHeight={140} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')}
        columns={[
          { accessor: 'code', title: t('pm.meterCode'), noWrap: true, render: (x, i) => can(P.pmManage) ? <Anchor {...helpFirst(i, 'pm.meters.first')} fz="sm" onClick={() => open(x)}>{x.code}</Anchor> : x.code },
          { accessor: 'name', title: t('common.name') },
          ...(assetId ? [] : [{ accessor: 'assetNumber', title: t('wo.asset'), render: (x: MeterItem) => <Anchor component={Link} to={`/assets/${x.assetId}`} fz="sm">{x.assetNumber}</Anchor> }]),
          { accessor: 'currentReading', title: t('pm.current'), textAlign: 'right', render: (x) => x.currentReading != null ? `${fmtNumber(x.currentReading)} ${x.unit}` : '—' },
          { accessor: 'lastReadAt', title: t('pm.lastRead'), noWrap: true, render: (x) => fmtDateTime(x.lastReadAt) },
          { accessor: 'schedules', title: t('pm.schedules'), textAlign: 'right' },
          { accessor: 'sourceCode', title: t('pm12.follows'), render: (x) => x.sourceCode ?? '' },
          { accessor: 'actions', title: '', textAlign: 'right', render: (x, i) => <Button {...helpFirst(i, 'pm.meters.log')} size="compact-xs" variant="light" leftSection={<IconGauge size={12} />} onClick={() => setReading(x)}>{can(P.metersRecord) ? t('pm.logReading') : t('pm.readings')}</Button> },
        ]} />
      <Modal opened={opened} onClose={m.close} title={editing ? editing.code : t('pm.newMeter')}>
        <form onSubmit={submit}><Stack>
          <SimpleGrid cols={2}><TextInput label={t('pm.meterCode')} required {...form.getInputProps('code')} /><TextInput label={t('pm.unitLabel')} required placeholder={t('pm.unitPlaceholder')} {...form.getInputProps('unit')} /></SimpleGrid>
          <TextInput label={t('common.name')} required {...form.getInputProps('name')} />
          {!assetId && <AssetPicker label={t('wo.asset')} value={form.values.assetId} onChange={(v) => form.setFieldValue('assetId', v)} error={form.errors.assetId}
            initial={editing ? { id: editing.assetId, assetNumber: editing.assetNumber, name: editing.assetName } : null} />}
          <NumberInput label={t('pm.maxDaily')} min={0} decimalScale={3} {...form.getInputProps('maxDailyIncrement')} />
          <Select label={t('pm12.followsMeter')} description={t('pm12.followsMeterHint')} clearable searchable error={form.errors.sourceMeterId}
            data={(allMeters ?? []).filter((x) => x.id !== editing?.id && x.unit.trim().toLowerCase() === form.values.unit.trim().toLowerCase())
              .map((x) => ({ value: x.id, label: `${x.code} · ${x.name} (${x.assetNumber})` }))} {...form.getInputProps('sourceMeterId')} />
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="flex-end"><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack></form>
      </Modal>
      <ReadingDrawer meter={reading} onClose={() => setReading(null)} />
    </Card>
  );
}

function ReadingDrawer({ meter, onClose }: { meter: MeterItem | null; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const [needsConfirm, setNeedsConfirm] = useState(false);
  const form = useForm({ initialValues: { value: '' as number | '', readAt: new Date() as Date | null, note: '' } });
  const { data } = useQuery({ queryKey: ['meter-readings', meter?.id], queryFn: () => get<MeterReadingItem[]>(`/meters/${meter!.id}/readings`), enabled: !!meter });
  const submit = form.onSubmit(async (v) => {
    try {
      const r = await post<{ generated: PmRunResult[] }>(`/meters/${meter!.id}/readings`, { ...v, value: v.value === '' ? null : v.value, readAt: v.readAt ? dayjs(v.readAt).toISOString() : null, confirm: needsConfirm });
      const created = r.generated.filter((x) => x.workOrderNumber).map((x) => x.workOrderNumber);
      notifySuccess(created.length ? t('pm.readingTriggered', { list: created.join(', ') }) : t('pm.readingSaved'));
      setNeedsConfirm(false); form.setValues({ value: '', readAt: new Date(), note: '' });
      await qc.invalidateQueries({ queryKey: ['meters'] }); await qc.invalidateQueries({ queryKey: ['meter-readings', meter?.id] }); await qc.invalidateQueries({ queryKey: ['pm-schedules'] });
    } catch (e) {
      if (e instanceof ApiError && e.fieldErrors.value) setNeedsConfirm(true);
      handleFormError(form, e);
    }
  });
  return (
    <Drawer opened={!!meter} onClose={() => { setNeedsConfirm(false); onClose(); }} position="right" size="md" title={meter ? `${meter.code} · ${meter.name}` : ''}>
      {meter && <Stack>
        <Group><Text c="dimmed" fz="sm">{t('pm.current')}:</Text><Text fw={600}>{meter.currentReading != null ? `${fmtNumber(meter.currentReading)} ${meter.unit}` : '—'}</Text></Group>
        {can(P.metersRecord) && (
          <form onSubmit={submit}><Stack gap="xs">
            <SimpleGrid cols={2}>
              <NumberInput data-help="pm.meters.reading" label={`${t('pm.reading')} (${meter.unit})`} required decimalScale={3} {...form.getInputProps('value')} onChange={(v) => { setNeedsConfirm(false); form.setFieldValue('value', v === '' ? '' : Number(v)); }} />
              <DateInput label={t('wo.date')} valueFormat="DD MMM YYYY" maxDate={new Date()} {...form.getInputProps('readAt')} />
            </SimpleGrid>
            <TextInput label={t('common.notes')} {...form.getInputProps('note')} />
            <Button data-help="pm.meters.confirm" type="submit" color={needsConfirm ? 'orange' : undefined} loading={form.submitting}>{needsConfirm ? t('pm.confirmReading') : t('pm.logReading')}</Button>
          </Stack></form>
        )}
        <Title order={6} mt="md">{t('pm.readings')}</Title>
        <Table verticalSpacing={4}><Table.Tbody>
          {(data ?? []).map((r) => (
            <Table.Tr key={r.id}><Table.Td>{fmtDateTime(r.readAt)}</Table.Td><Table.Td ta="end" fw={500}>{fmtNumber(r.value)} {meter.unit}</Table.Td><Table.Td><Text fz="xs" c="dimmed">{r.byName}{r.note && ` · ${r.note}`}</Text></Table.Td></Table.Tr>
          ))}
        </Table.Tbody></Table>
      </Stack>}
    </Drawer>
  );
}
