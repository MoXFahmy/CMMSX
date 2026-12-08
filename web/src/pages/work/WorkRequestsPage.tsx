import { DiagnosisPanel } from '@/components/DiagnosisPanel';
import { useEffect, useState } from 'react';
import { Alert, Anchor, Badge, Box, Button, Card, Checkbox, Drawer, Group, Modal, MultiSelect, Select, SimpleGrid, Stack, Tabs, Text, TextInput, Textarea, Title } from '@mantine/core';
import { DateInput, DateTimePicker } from '@mantine/dates';
import dayjs from 'dayjs';
import { SlaText } from '@/components/SlaBadge';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconCheck, IconPlus, IconPrinter, IconSearch, IconX } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { SourceBanner } from './SourceBanner';
import { CoveredBanner } from '@/components/CoveredBanner';
import { type AccessWindow, type AssetDetail, type Lookup, type Paged, type RequestType, type TenantSettings, type WorkRequestDetail, type WorkRequestListItem, type WorkRequestStatus } from '@/api/types';
import { AccessWindowsEditor, AccessWindowsList, StoppedBadge } from '@/components/AccessWindowsEditor';
import { windowProblem } from '@/components/accessWindows';
import { usableRecipients } from './requestForm';
import { mapsOn } from '@/map/mapsOn';
import { SpotFields } from './SpotFields';
import { chainageVisible, spotBody } from './workSpot';
import { CodeSelect } from '@/components/CodeSelect';
import { CostCentrePicker } from '@/components/CostCentrePicker';
import { FeedbackPanel, RequestComments } from './RequestLoop';
import { P, useAuth } from '@/auth/AuthContext';
import { apiQuery, WR_TABS, wrDefaultTab } from '@/components/list/apiQueries';
import { PageHeader } from '@/components/PageHeader';
import { useHierarchy } from '@/components/LocationPicker';
import { PlacePicker } from '@/components/place/PlacePicker';
import { usePlaceFields } from '@/components/place/usePlaceFields';
import { EmployeePicker } from '@/components/EmployeePicker';
import { Attachments } from '@/components/Attachments';
import { AssetCheck } from '@/components/AssetCheck';
import { PriorityBadge, WrStatusBadge } from '@/components/WorkBadges';
import { dateTimeFormat, fmtDate, fmtDateTime, handleFormError, notifyError, notifySuccess, toIsoDate } from '@/components/utils';
import { FilterChips, ListTools, useListColumns, useListParams, type FilterDef, type ListColumn } from '@/components/list';
import { listDefault, listItems } from '@/components/listLabels';
import { pick } from '@/components/bilingual';
import { helpFirst } from '@/help/shell/anchor';
import { CodeText } from '@/components/CodeText';

export function WorkRequestsPage() {
  const { t } = useTranslation();
  const { can, terms } = useAuth();
  const lp = useListParams<WorkRequestListItem>({ sort: 'createdAt', dir: 'desc' });
  const { p, set } = lp;
  const [newOpen, newM] = useDisclosure(p('new') === '1');
  const tab = p('tab') || wrDefaultTab(can);
  const openId = p('open') || null;
  const { data: h } = useHierarchy();
  const { data: filterAsset } = useQuery({ queryKey: ['asset', p('assetId')], queryFn: () => get<AssetDetail>(`/assets/${p('assetId')}`), enabled: !!p('assetId') });
  // 0.29.5: site, location and asset stay linked; one URL update for all three.
  const place = usePlaceFields({
    mode: 'filter', value: { siteId: p('siteId') || null, locationId: p('locationId') || null, assetId: p('assetId') || null },
    onChange: (v) => set({ siteId: v.siteId, locationId: v.locationId, assetId: v.assetId }),
    initialAsset: filterAsset && p('assetId') ? { id: p('assetId'), assetNumber: filterAsset.assetNumber, name: filterAsset.name, siteId: filterAsset.siteId, locationId: filterAsset.locationId ?? null } : null,
  });
  const listQuery = apiQuery('work-requests', lp.params, can);
  const { data, isFetching } = useQuery({
    queryKey: ['work-requests', listQuery, lp.page, lp.pageSize], placeholderData: (prev) => prev,
    queryFn: () => get<Paged<WorkRequestListItem>>('/work-requests', { ...listQuery, page: lp.page, pageSize: lp.pageSize }),
  });
  const { data: summary } = useQuery({ queryKey: ['work-requests', 'summary'], queryFn: () => get<{ status: WorkRequestStatus; count: number }[]>('/work-requests/summary') });
  const count = (s?: WorkRequestStatus) => (summary ?? []).filter((x) => !s || x.status === s).reduce((a, b) => a + b.count, 0);
  // Opening a request or the new-request form doesn't go back to page 1.
  const setKeep = (k: 'open' | 'new', v: string | null) => set({ [k]: v, page: lp.p('page') || null });

  const allColumns: ListColumn<WorkRequestListItem>[] = [
    { accessor: 'number', title: t('wr.number'), sortable: true, noWrap: true, render: (r, i) => <Text {...helpFirst(i, 'req.list.first')} fw={600} fz="sm" c="action"><CodeText>{r.number}</CodeText></Text> },
    { accessor: 'title', title: t('common.name'), sortable: true, width: 320,
      render: (r) => <Stack gap={0}><Text fz="sm" lineClamp={1}>{r.title}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{[r.assetNumber && `${r.assetNumber} · ${r.assetName}`, r.locationName, r.siteName].filter(Boolean).join(' · ')}</Text></Stack> },
    { accessor: 'status', title: t('common.status'), sortable: true, noWrap: true, render: (r) => <WrStatusBadge status={r.status} /> },
    { accessor: 'priority', title: t('priority.label'), sortable: true, noWrap: true, render: (r) => <PriorityBadge value={r.priority} /> },
    { accessor: 'type', title: t('workType.label'), noWrap: true, render: (r) => t(`workType.${r.type}`) },
    { accessor: 'requestTypeName', title: t('requestTypes.label'), noWrap: true, render: (r) => r.requestTypeName ?? '—' },
    { accessor: 'symptomName', title: t('codes.symptom'), noWrap: true, render: (r) => r.symptomName ?? '—' },
    { accessor: 'site', title: terms.site, sortable: true, noWrap: true, export: [{ key: 'siteName' }], render: (r) => r.siteName },
    { accessor: 'location', title: terms.location, noWrap: true, export: [{ key: 'locationName' }], render: (r) => r.locationName ?? '—' },
    { accessor: 'asset', title: terms.asset, noWrap: true, export: [{ key: 'assetNumber' }, { key: 'assetName', title: `${terms.asset} · ${t('common.name')}` }],
      render: (r) => (r.assetNumber ? `${r.assetNumber} · ${r.assetName}` : '—') },
    { accessor: 'requesterName', title: t('wr.requester') },
    { accessor: 'requiredBy', title: t('wr.requiredBy'), sortable: true, noWrap: true, render: (r) => fmtDate(r.requiredBy) },
    { accessor: 'deadline', title: t('wo.due'), noWrap: true, export: [{ key: 'respondBy', title: t('sla.respondBy') }, { key: 'dueAt', title: t('wo.dueAt') }, { key: 'responseState', title: t('sla.responseState') }, { key: 'completionState', title: t('sla.completionState') }],
      render: (r) => (
        <Stack gap={0}>
          {r.status === 'New' && r.respondBy && <Group gap={4} wrap="nowrap"><Text fz="xs" c="dimmed">{t('sla.respond')}</Text><SlaText fz="xs" deadline={r.respondBy} state={r.responseState} /></Group>}
          <SlaText deadline={r.dueAt} state={r.completionState} />
        </Stack>
      ) },
    { accessor: 'createdAt', title: t('wo.createdOn'), sortable: true, noWrap: true, render: (r) => fmtDateTime(r.createdAt) },
    { accessor: 'workOrderNumber', title: t('wr.workOrder'), noWrap: true,
      render: (r) => r.workOrderId ? <Anchor component={Link} to={`/work-orders/${r.workOrderId}`} fz="sm" onClick={(e) => e.stopPropagation()}>{r.workOrderNumber}</Anchor> : '—' },
  ];
  const cols = useListColumns('work-requests', allColumns, { defaultHidden: ['type', 'site', 'location', 'asset', 'requiredBy', 'requestTypeName'] });
  const chips: FilterDef[] = [
    { keys: ['search'], label: t('common.search') },
    { keys: ['siteId'], label: terms.site, format: ([v]) => h?.sites.find((s) => s.id === v)?.name ?? '…' },
    { keys: ['locationId'], label: terms.location, format: ([v]) => h?.locations.find((l) => l.id === v)?.name ?? '…' },
    { keys: ['assetId'], label: terms.asset, format: () => (filterAsset ? `${filterAsset.assetNumber} ${filterAsset.name}` : '…') },
  ];

  return (
    <>
      <PageHeader title={t('wr.title')} subtitle={t('wr.subtitle')}
        actions={can(P.requestsCreate) && <Button data-help="req.list.new" leftSection={<IconPlus size={16} />} onClick={newM.open}>{t('wr.new')}</Button>} />
      <Card p="sm" mb="md">
        <Group gap="xs" align="flex-end" wrap="wrap">
          <TextInput data-help="req.list.search" placeholder={t('wr.searchPlaceholder')} leftSection={<IconSearch size={16} />} value={lp.search} onChange={(e) => lp.setSearch(e.currentTarget.value)} w={{ base: '100%', sm: 260 }} />
          <Box w={{ base: '100%', xs: 200 }}>{place.site}</Box>
          <Box w={{ base: '100%', xs: 220 }}>{place.location}</Box>
          <Box w={{ base: '100%', xs: 220 }}>{place.asset}</Box>
          <Group gap={6} ms="auto">
            <ListTools list="work-requests" lp={lp} cols={cols} exportPath="/work-requests/export" exportQuery={listQuery} total={data?.total} />
          </Group>
        </Group>
        <FilterChips defs={chips} p={p} set={set} />
      </Card>
      <Tabs value={tab} onChange={(v) => set({ tab: v })} mb="sm">
        <Tabs.List>{WR_TABS.map((x) => <Tabs.Tab key={x.key} value={x.key} rightSection={x.late ? undefined : <Badge size="xs" variant="default" circle>{count(x.status)}</Badge>}>
          {x.late ? <Text span c="red" fz="sm">{t('sla.lateFilter')}</Text> : x.status ? t(`wrStatus.${x.status}`) : t('wo.all')}</Tabs.Tab>)}</Tabs.List>
      </Tabs>
      <Card p={0}>
        <DataTable<WorkRequestListItem> minHeight={240} withTableBorder={false} highlightOnHover striped verticalSpacing="xs" fetching={isFetching}
          records={data?.items ?? []} columns={cols.columns} noRecordsText={t('common.noRecords')} totalRecords={data?.total ?? 0} recordsPerPage={lp.pageSize} page={lp.page}
          onPageChange={(n) => set({ page: String(n) })} recordsPerPageOptions={[25, 50, 100]} recordsPerPageLabel={t('common.perPage')} onRecordsPerPageChange={(n) => set({ pageSize: String(n) })}
          sortStatus={lp.sort} onSortStatusChange={lp.setSort}
          rowClassName={() => 'clickable-row'} onRowClick={({ record }) => setKeep('open', record.id)}
          paginationText={({ from, to, totalRecords }) => `${from}–${to} / ${totalRecords}`} />
      </Card>
      <RequestFormModal opened={newOpen} onClose={() => { newM.close(); setKeep('new', null); }} />
      <RequestDrawer id={openId} onClose={() => setKeep('open', null)} />
    </>
  );
}

/**
 * The new-request form. `place` starts it at a site or location (the home page's location card, 0.22.0); `spot` is the point tapped on the map
 * (0.42.0), kept on the request.
 */
export function RequestFormModal({ opened, onClose, assetId, place, spot }: {
  opened: boolean; onClose: () => void; assetId?: string; place?: { siteId: string; locationId?: string | null }; spot?: { lat: number; lng: number } | null;
}) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const on = mapsOn(me);
  const qc = useQueryClient();
  const { data: asset } = useQuery({ queryKey: ['asset', assetId], queryFn: () => get<AssetDetail>(`/assets/${assetId}`), enabled: !!assetId && opened });
  // 0.42.0: the spot (taken off with Remove) and, for a linear asset, where along it.
  const [spotNow, setSpotNow] = useState(spot ?? null);
  const [from, setFrom] = useState<number | ''>('');
  const [to, setTo] = useState<number | ''>('');
  const blank = { title: '', description: '', siteId: null as string | null, locationId: null as string | null, assetId: null as string | null, priority: listDefault('priority', 'Medium'), type: listDefault('workType', 'Corrective'),
    requesterName: me?.user.fullName ?? '', requesterPhone: '', requiredBy: null as Date | null, assetIsDown: false,
    requestTypeId: null as string | null, extraRecipientIds: [] as string[], accessWindows: [] as AccessWindow[], symptomId: null as string | null,
    costCentreId: null as string | null };
  const form = useForm({ initialValues: blank, validate: { accessWindows: (v) => (windowProblem(v) ? t(windowProblem(v)!) : null) } });
  const { data: types } = useQuery({ queryKey: ['request-types'], queryFn: () => get<RequestType[]>('/request-types'), enabled: opened });
  const { data: people } = useQuery({ queryKey: ['request-people', form.values.siteId], queryFn: () => get<{ id: string; name: string }[]>('/work-requests/people', { siteId: form.values.siteId! }),
    enabled: opened && !!form.values.siteId, retry: false });
  // People the chosen site can't tell about the request leave the list (0.29.1), as soon as the site changes.
  useEffect(() => {
    const kept = usableRecipients(form.values.extraRecipientIds, form.values.siteId ? people : undefined);
    if (kept.length !== form.values.extraRecipientIds.length) form.setFieldValue('extraRecipientIds', kept);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [people, form.values.siteId, form.values.extraRecipientIds]);
  const chooseType = (id: string | null) => {
    const type = (types ?? []).find((x) => x.id === id);
    form.setValues({ requestTypeId: id, ...(type?.defaultPriority ? { priority: type.defaultPriority } : {}) });
  };
  const { data: chosen, isLoading: chosenLoading } = useQuery({ queryKey: ['asset', form.values.assetId], queryFn: () => get<AssetDetail>(`/assets/${form.values.assetId}`), enabled: opened && on && !!form.values.assetId });
  const linear = chainageVisible(chosen, on);
  const assetUnknown = !!form.values.assetId && !chosen; // loading, or the read failed: keep the chainage as it is
  useEffect(() => {
    if (!opened) return;
    setSpotNow(spot ?? null); setFrom(''); setTo('');
    form.setValues(asset ? { ...blank, siteId: asset.siteId, locationId: asset.locationId ?? null, assetId: asset.id }
      : place ? { ...blank, siteId: place.siteId, locationId: place.locationId ?? null } : blank);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [opened, asset, place?.siteId, place?.locationId, spot?.lat, spot?.lng]);
  const submit = form.onSubmit(async (v) => {
    try {
      const r = await post<{ id: string; number: string }>('/work-requests', { ...v, requiredBy: toIsoDate(v.requiredBy), assetIsDown: !!v.assetId && v.assetIsDown,
        ...spotBody({ spot: spotNow, from, to, linear, assetUnknown }, on) });
      notifySuccess(t('wr.submitted', { number: r.number }));
      await qc.invalidateQueries({ queryKey: ['work-requests'] }); await qc.invalidateQueries({ queryKey: ['dashboard'] });
      if (v.assetId && v.assetIsDown) { await qc.invalidateQueries({ queryKey: ['asset', v.assetId] }); await qc.invalidateQueries({ queryKey: ['assets'] }); }
      onClose();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened={opened} onClose={onClose} title={t('wr.new')} size="lg">
      <form onSubmit={submit}><Stack>
        {(types ?? []).some((x) => x.isActive) && (
          <Select data-help="req.form.type" label={t('requestTypes.label')} clearable data={(types ?? []).filter((x) => x.isActive).map((x) => ({ value: x.id, label: pick(x.name, x.nameAr) }))}
            value={form.values.requestTypeId} onChange={chooseType} error={form.errors.requestTypeId} />
        )}
        <TextInput data-help="req.form.what" label={t('wr.whatsWrong')} required data-autofocus {...form.getInputProps('title')} />
        <Textarea label={t('wr.details')} autosize minRows={3} {...form.getInputProps('description')} />
        <PlacePicker assetHelp={{ 'data-help': 'req.form.asset' }} mode="form" value={{ siteId: form.values.siteId, locationId: form.values.locationId, assetId: form.values.assetId }}
          onChange={(pv) => form.setValues(pv)} errors={{ siteId: form.errors.siteId, locationId: form.errors.locationId, assetId: form.errors.assetId }}
          assetLabel={t('wo.asset')} initialAsset={asset ? { id: asset.id, assetNumber: asset.assetNumber, name: asset.name } : null} />
        <AssetCheck assetId={form.values.assetId} />
        {on && <SpotFields linear={linear} from={from} to={to} onFrom={setFrom} onTo={setTo} spot={spotNow} onRemoveSpot={() => setSpotNow(null)}
          errors={{ from: form.errors.chainageFromKm as string | undefined, to: form.errors.chainageToKm as string | undefined, spot: (form.errors.latitude ?? form.errors.longitude) as string | undefined }} />}
        <CostCentrePicker value={form.values.costCentreId} onChange={(v) => form.setFieldValue('costCentreId', v)} siteId={form.values.siteId}
          description={t('costCentres.overrideHint')} error={form.errors.costCentreId} />
        <CodeSelect path="/symptoms" label={t('codes.symptom')} description={t('codes.symptomHint')} value={form.values.symptomId}
          onChange={(v) => form.setFieldValue('symptomId', v)} error={form.errors.symptomId} />
        {form.values.assetId && <Checkbox data-help="req.form.down" label={t('downtime.assetIsDown')} description={t('downtime.assetIsDownHint')} color="red"
          {...form.getInputProps('assetIsDown', { type: 'checkbox' })} />}
        <SimpleGrid cols={{ base: 1, sm: 3 }}>
          <Select label={t('priority.label')} data={listItems('priority', t, form.values.priority)} {...form.getInputProps('priority')} />
          <Select label={t('workType.label')} data={listItems('workType', t, form.values.type)} {...form.getInputProps('type')} />
          <DateInput label={t('wr.requiredBy')} clearable valueFormat="DD MMM YYYY" {...form.getInputProps('requiredBy')} />
        </SimpleGrid>
        <SimpleGrid cols={2}>
          <TextInput label={t('wr.requester')} {...form.getInputProps('requesterName')} />
          <TextInput label={t('wr.phone')} {...form.getInputProps('requesterPhone')} />
        </SimpleGrid>
        <MultiSelect data-help="req.form.keep-informed" label={t('requestLoop.keepInformed')} description={t('requestLoop.keepInformedHint')} searchable clearable maxValues={10} disabled={!form.values.siteId}
          data={(people ?? []).map((p) => ({ value: p.id, label: p.name }))} {...form.getInputProps('extraRecipientIds')} />
        <AccessWindowsEditor value={form.values.accessWindows} onChange={(v) => form.setFieldValue('accessWindows', v)} error={form.errors.accessWindows} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="req.form.submit" type="submit" loading={form.submitting} disabled={chosenLoading}>{t('wr.new')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}

function RequestDrawer({ id, onClose }: { id: string | null; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [approveOpen, approve] = useDisclosure();
  const [rejectOpen, reject] = useDisclosure();
  const { data: r } = useQuery({ queryKey: ['work-request', id], queryFn: () => get<WorkRequestDetail>(`/work-requests/${id}`), enabled: !!id });
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const { data: org } = useQuery({ queryKey: ['settings'], queryFn: () => get<{ settings: TenantSettings }>('/settings'), enabled: !!id, retry: false });
  const rules = org?.settings.commentRequiredFor ?? ['reject', 'refuse'];
  const af = useForm({ initialValues: { priority: 'Medium' as string | null, type: 'Corrective' as string | null, tradeId: null as string | null, assigneeIds: [] as string[], dueAt: null as string | null, note: '' } });
  const rf = useForm({ initialValues: { note: '' } });
  const refresh = async () => { await qc.invalidateQueries({ queryKey: ['work-requests'] }); await qc.invalidateQueries({ queryKey: ['work-request', id] }); await qc.invalidateQueries({ queryKey: ['dashboard'] }); };
  const openApprove = () => { if (!r) return; af.setValues({ priority: r.priority, type: r.type, tradeId: r.requestType?.defaultTradeId ?? null, assigneeIds: [], dueAt: null, note: '' }); approve.open(); };
  const doApprove = af.onSubmit(async (v) => {
    try { const res = await post<{ workOrderId: string; number: string }>(`/work-requests/${id}/approve`, { ...v, dueAt: v.dueAt ? dayjs(v.dueAt).toISOString() : null, dueDate: null }); notifySuccess(t('wr.approved', { number: res.number })); approve.close(); await refresh(); navigate(`/work-orders/${res.workOrderId}`); }
    catch (e) { handleFormError(af, e); }
  });
  const doReject = rf.onSubmit(async (v) => { try { await post(`/work-requests/${id}/reject`, v); reject.close(); rf.reset(); await refresh(); } catch (e) { handleFormError(rf, e); } });
  const cancel = async () => { try { await post(`/work-requests/${id}/cancel`, {}); await refresh(); } catch (e) { notifyError(e); } };
  return (
    <Drawer opened={!!id} onClose={onClose} position="right" size="lg" title={r ? `${r.number}` : ''}>
      {r && (
        <Stack>
          <Group gap="xs"><WrStatusBadge status={r.status} /><PriorityBadge value={r.priority} /><Badge variant="default">{t(`workType.${r.type}`)}</Badge>
            {r.requestType && <Badge variant="light" color="grape">{r.requestType.name}</Badge>}<StoppedBadge show={r.onlyWhenStopped} /></Group>
          <Title order={4}>{r.title}</Title>
          {r.source && <SourceBanner source={r.source} />}
          <CoveredBanner covered={r.coveredBy} />
          {r.description && <Text fz="sm" style={{ whiteSpace: 'pre-wrap' }}>{r.description}</Text>}
          <Card><SimpleGrid cols={2} spacing="sm">
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('wo.location')}</Text><Text fz="sm">{[r.site.name, r.locationName].filter(Boolean).join(' › ')}</Text></Stack>
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('wo.asset')}</Text>{r.asset ? <Anchor component={Link} to={`/assets/${r.asset.id}`} fz="sm">{r.asset.assetNumber} · {r.asset.name}</Anchor> : <Text fz="sm">—</Text>}</Stack>
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('wr.requester')}</Text><Text fz="sm">{r.requesterName ?? r.createdBy}{r.requesterPhone && ` · ${r.requesterPhone}`}</Text></Stack>
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('wr.requiredBy')}</Text><Text fz="sm">{fmtDate(r.requiredBy)}</Text></Stack>
            {r.symptom && <Stack gap={2}><Text fz="xs" c="dimmed">{t('codes.symptom')}</Text><Text fz="sm">{r.symptom.code} · {r.symptom.name}</Text></Stack>}
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('sla.respondBy')}</Text><SlaText deadline={r.sla.respondBy} state={r.sla.response} /></Stack>
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('wo.due')}</Text><SlaText deadline={r.dueAt} state={r.sla.completion} /></Stack>
            <Stack gap={2}><Text fz="xs" c="dimmed">{t('wo.createdOn')}</Text><Text fz="sm">{fmtDateTime(r.createdAt)}</Text></Stack>
            {r.extraRecipients.length > 0 && <Stack gap={2}><Text fz="xs" c="dimmed">{t('requestLoop.keepInformed')}</Text><Text fz="sm">{r.extraRecipients.map((p) => p.name).join(', ')}</Text></Stack>}
          </SimpleGrid></Card>
          <AccessWindowsList windows={r.accessWindows} />
          <DiagnosisPanel kind="request" id={r.id} hasAsset={!!r.asset} canRun={can(P.requestsManage)} canPlan={false} />
          {r.status !== 'New' && (
            <Alert color={r.status === 'Approved' ? 'teal' : 'gray'} title={`${t('wr.decision')}: ${t(`wrStatus.${r.status}`)}`}>
              <Stack gap={4}>{r.decisionNote && <Text fz="sm">{r.decisionNote}</Text>}<Text fz="xs" c="dimmed">{r.decidedBy} · {fmtDateTime(r.decidedAt)}</Text>
                {r.workOrder && <Anchor data-help="req.page.work-order" component={Link} to={`/work-orders/${r.workOrder.id}`} fz="sm">{t('wr.workOrder')} {r.workOrder.number} ({t(`woStatus.${r.workOrder.status}`)})</Anchor>}</Stack>
            </Alert>
          )}
          <Group justify="flex-end">
            <Button variant="subtle" size="xs" leftSection={<IconPrinter size={14} />} component="a" href={`/work-requests/${r.id}/print`} target="_blank">{t('print.printReceipt')}</Button>
          </Group>
          {r.status === 'New' && (
            <Group>
              {can(P.requestsManage) && <Button data-help="req.page.approve" leftSection={<IconCheck size={16} />} onClick={openApprove}>{t('wr.approve')}</Button>}
              {can(P.requestsManage) && <Button data-help="req.page.reject" variant="default" color="red" leftSection={<IconX size={16} />} onClick={reject.open}>{t('wr.reject')}</Button>}
              {r.canCancel && !can(P.requestsManage) && <Button variant="default" onClick={cancel}>{t('wr.cancel')}</Button>}
            </Group>
          )}
          <FeedbackPanel requestId={r.id} awaiting={r.awaitingFeedback} canAnswer={r.canAnswer} feedback={r.feedback ?? []} refuseNeedsComment={rules.includes('refuse')} onDone={refresh} />
          <RequestComments requestId={r.id} />
          <Title order={6}>{t('wo.files')}</Title>
          <Attachments entityType="WorkRequest" entityId={r.id} canEdit={r.status === 'New' && can(P.requestsCreate)} />
        </Stack>
      )}
      <Modal opened={approveOpen} onClose={approve.close} title={t('wr.approveTitle')} size="lg">
        <form onSubmit={doApprove}><Stack>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <Select data-help="req.approve.priority" label={t('priority.label')} data={listItems('priority', t, af.values.priority)} {...af.getInputProps('priority')} />
            <Select label={t('workType.label')} data={listItems('workType', t, af.values.type)} {...af.getInputProps('type')} />
            <Select label={t('wo.trade')} clearable data={(trades ?? []).filter((x) => x.isActive).map((x) => ({ value: x.id, label: x.name }))} {...af.getInputProps('tradeId')} />
          </SimpleGrid>
          <EmployeePicker label={t('wo.assignees')} value={af.values.assigneeIds} onChange={(v) => af.setFieldValue('assigneeIds', v)} siteId={r?.siteId} tradeId={af.values.tradeId} />
          {/* Empty: the priority's target from when the request was raised (recomputed if the priority changes here). */}
          <DateTimePicker label={t('wo.dueAt')} clearable valueFormat={dateTimeFormat()} {...af.getInputProps('dueAt')}
            placeholder={r?.dueAt && af.values.priority === r.priority ? fmtDateTime(r.dueAt) : t('wo.dueAtHint')}
            description={r?.requiredBy && (
              <Anchor fz="xs" onClick={() => af.setFieldValue('dueAt', `${r.requiredBy} 23:59:00`)}>{t('wr.useNeededBy', { date: fmtDate(r.requiredBy) })}</Anchor>
            )} />
          <Textarea label={t('wo.note')} autosize {...af.getInputProps('note')} />
          <Group justify="flex-end"><Button variant="default" onClick={approve.close}>{t('common.cancel')}</Button><Button data-help="req.approve.save" type="submit" loading={af.submitting}>{t('wr.approve')}</Button></Group>
        </Stack></form>
      </Modal>
      <Modal opened={rejectOpen} onClose={reject.close} title={t('wr.rejectTitle')}>
        <form onSubmit={doReject}><Stack>
          <Textarea data-help="req.reject.reason" label={t('wr.reason')} required={rules.includes('reject')} autosize minRows={2} {...rf.getInputProps('note')} />
          <Group justify="flex-end"><Button variant="default" onClick={reject.close}>{t('common.cancel')}</Button><Button type="submit" color="red" loading={rf.submitting}>{t('wr.reject')}</Button></Group>
        </Stack></form>
      </Modal>
    </Drawer>
  );
}
