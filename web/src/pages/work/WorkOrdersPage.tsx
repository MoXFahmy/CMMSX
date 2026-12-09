import { useEffect, useMemo, useState } from 'react';
import { Anchor, Badge, Box, Button, Card, Collapse, Flex, Group, Menu, Modal, MultiSelect, SegmentedControl, Select, SimpleGrid, Stack, Tabs, Text, Textarea, TextInput, ActionIcon, Tooltip, type CheckboxProps } from '@mantine/core';
import { DatePickerInput } from '@mantine/dates';
import { useDisclosure, useHotkeys, useViewportSize } from '@mantine/hooks';
import dayjs from 'dayjs';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { SlaText } from '@/components/SlaBadge';
import { DataTable } from 'mantine-datatable';
import { IconAdjustmentsHorizontal, IconFilterOff, IconFlag, IconPlus, IconSearch, IconUserPlus, IconCoin, IconArrowsExchange, IconChecks } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { HOLD_REASONS, type AssetDetail, type HoldReason, type Lookup, type Paged, type WorkOrderListItem, type WorkOrderStatus, type WorkPriority } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { mapsOn } from '@/map/mapsOn';
import { PageHeader } from '@/components/PageHeader';
import { teamOptions, useTeams } from '@/components/teams';
import { useHierarchy } from '@/components/LocationPicker';
import { usePlaceFields } from '@/components/place/usePlaceFields';
import { EmployeePicker, useEmployees } from '@/components/EmployeePicker';
import { PriorityBadge, WoStatusBadge } from '@/components/WorkBadges';
import { fmtDate, notifyError } from '@/components/utils';
import { StoppedBadge } from '@/components/AccessWindowsEditor';
import { ChangeCostCentreModal } from './ChangeCostCentre';
import { apiQuery, WO_TABS } from '@/components/list/apiQueries';
import { BulkBar, FilterChips, ListTools, listText, rangeText, showBulkResult, useListColumns, useListParams, type BulkResult, type FilterDef, type ListColumn } from '@/components/list';
import { listItems } from '@/components/listLabels';
import { codeFilterOptions, lookupName } from '@/components/codes';
import { groupData, useAssetGroups } from '@/components/ReferencePickers';
import { pick } from '@/components/bilingual';
import { CodeText } from '@/components/CodeText';
import { placeText } from '@/components/place/placeText';
import { WorkOrderSidePanel } from './WorkOrderSidePanel';
import { CodeCheckCell } from './CodeCheckPanel';
import { rowClickOpensPanel, rowDensity, setRowDensity, type RowDensity } from './sidePanel';
import { helpFirst } from '@/help/shell/anchor';

/** Filters behind "More filters"; they live in the address like the others. */
const EXTRA_FILTERS = ['locationId', 'assetId', 'assetGroupId', 'assigneeId', 'teamId', 'createdFrom', 'createdTo', 'dueFrom', 'dueTo', 'source', 'completedFrom', 'cancelReasonId', 'onlyWhenStopped', 'groupId',
  'completedTo', 'symptomId', 'causeId', 'remedyId', 'inFailureTree', 'codeCheck'] as const;
/** The code check filter (0.31.0): still flagged, reviewed by a supervisor (confirmed or corrected), or either. */
const CODE_CHECK_FILTERS = ['flagged', 'reviewed', 'any'] as const;
const isoDay = (d: string | Date | null) => (d ? dayjs(d).format('YYYY-MM-DD') : null);

/** Statuses a bulk change offers; closing, cancelling (and reopening those) need the close permission, as one at a time. */
const BULK_STATUSES: WorkOrderStatus[] = ['InProgress', 'OnHold', 'Completed', 'Open', 'Closed', 'Cancelled'];

type BulkBody = { status?: { status: WorkOrderStatus; holdReason?: HoldReason | null; completionNotes?: string | null; cancelReasonId?: string | null; note?: string | null }; priority?: WorkPriority; addAssigneeIds?: string[] };

export function WorkOrdersPage() {
  const { t } = useTranslation();
  const { can, terms, me } = useAuth();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const lp = useListParams<WorkOrderListItem>({ sort: 'createdAt', dir: 'desc' });
  const { p, set } = lp;
  const tab = p('tab') || 'active';
  const view = p('view') || 'everyone';
  const listQuery = apiQuery('work-orders', lp.params, can);
  /** The filters without tab and sort: the counts on the tabs. */
  const base = Object.fromEntries(Object.entries(listQuery).filter(([k]) => !['status', 'sort', 'dir'].includes(k)));
  const { data, isFetching } = useQuery({
    queryKey: ['work-orders', listQuery, lp.page, lp.pageSize],
    queryFn: () => get<Paged<WorkOrderListItem>>('/work-orders', { ...listQuery, page: lp.page, pageSize: lp.pageSize }),
    placeholderData: (prev) => prev,
  });
  const { data: summary } = useQuery({ queryKey: ['work-orders', 'summary', base], queryFn: () => get<{ byStatus: { status: WorkOrderStatus; count: number }[]; overdue: number }>('/work-orders/summary', base) });
  const { data: h } = useHierarchy();
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const { data: cancelReasons } = useQuery({ queryKey: ['cancel-reasons'], queryFn: () => get<Lookup[]>('/cancel-reasons') });
  // Symptom, cause and remedy (0.14.0): filters (a code, or "none" for not recorded) and their chips.
  const { data: symptoms } = useQuery({ queryKey: ['codes', '/symptoms'], queryFn: () => get<Lookup[]>('/symptoms') });
  const { data: causes } = useQuery({ queryKey: ['codes', '/failure-codes'], queryFn: () => get<Lookup[]>('/failure-codes') });
  const { data: remedies } = useQuery({ queryKey: ['codes', '/remedies'], queryFn: () => get<Lookup[]>('/remedies') });
  // Chips and options read the reader's name (0.28.0-2); the filter values stay ids.
  const codeName = (list: Lookup[] | undefined) => ([v]: string[]) => (v === 'none' ? t('codes.notRecorded') : lookupName(list, v));
  const codeFilter = (list: Lookup[] | undefined) => codeFilterOptions(list, t('codes.notRecorded'));
  const { data: filterAsset } = useQuery({ queryKey: ['asset', p('assetId')], queryFn: () => get<AssetDetail>(`/assets/${p('assetId')}`), enabled: !!p('assetId') });
  const count = (s: WorkOrderStatus[] | null) => (summary?.byStatus ?? []).filter((x) => !s || s.includes(x.status)).reduce((a, b) => a + b.count, 0);
  const filtersActive = ['search', 'siteId', 'priority', 'type', 'tradeId', ...EXTRA_FILTERS].some((k) => p(k));
  const tradeOpts = useMemo(() => (trades ?? []).map((x) => ({ value: x.id, label: x.name })), [trades]);
  const { data: teams } = useTeams(p('siteId') || null);
  const extraCount = [p('locationId'), p('assetId'), p('assetGroupId'), p('assigneeId'), p('teamId'), p('createdFrom') || p('createdTo'), p('dueFrom') || p('dueTo'), p('source'), p('codeCheck')].filter(Boolean).length; // "completed since" shows as a chip only
  const [moreOpen, more] = useDisclosure(extraCount > 0);
  const { data: groups } = useAssetGroups();
  // 0.29.5: site, location and asset stay linked (a location fills its site, an asset fills its site); one URL update for all three.
  const place = usePlaceFields({
    mode: 'filter', value: { siteId: p('siteId') || null, locationId: p('locationId') || null, assetId: p('assetId') || null },
    onChange: (v) => set({ siteId: v.siteId, locationId: v.locationId, assetId: v.assetId, ...(v.siteId !== (p('siteId') || null) ? { assigneeId: null } : {}) }),
    initialAsset: filterAsset && p('assetId') ? { id: p('assetId'), assetNumber: filterAsset.assetNumber, name: filterAsset.name, siteId: filterAsset.siteId, locationId: filterAsset.locationId ?? null } : null,
  });
  const { data: employees } = useEmployees(p('siteId') || null);
  const empOpts = useMemo(() => (employees ?? []).map((e) => ({ value: e.id, label: e.fullName })), [employees]);
  const sources: Record<string, string> = { pm: t('wo.sourcePm'), request: t('wo.sourceRequest'), direct: t('wo.sourceDirect') };
  // The code check (0.31.0): its column and filter show while the organization has it on, or when a link asked for it.
  const codeCheckOn = me?.tenant.settings.codeCheckEnabled !== false || !!p('codeCheck');

  const allColumns: ListColumn<WorkOrderListItem>[] = [
    { accessor: 'number', title: t('wo.number'), sortable: true, noWrap: true,
      render: (w, i) => <Anchor {...helpFirst(i, 'wo.list.first')} component={Link} to={`/work-orders/${w.id}`} fw={600} fz="sm" onClick={(e) => e.stopPropagation()}><CodeText>{w.number}</CodeText></Anchor> },
    { accessor: 'title', title: t('common.name'), sortable: true, width: 320,
      // The asset rides on the second line (the asset column is hidden by default), so the export keeps it with the title.
      export: [{ key: 'title' }, { key: 'assetNumber', title: terms.asset }, { key: 'assetName', title: `${terms.asset} · ${t('common.name')}` }],
      render: (w) => <Stack gap={0} style={{ minWidth: 0 }}><Group gap={4} wrap="nowrap"><Text fz="sm" fw={500} lineClamp={1}>{w.title}</Text><StoppedBadge show={w.onlyWhenStopped} size="xs" /></Group>
        <Text fz="xs" c="dimmed" lineClamp={1}>{w.assetNumber && <CodeText>{w.assetNumber}</CodeText>}{(() => { const rest = placeText({ ...w, assetNumber: null }, { withSite: false }); return w.assetNumber && rest ? ` · ${rest}` : rest; })()}
          {` · ${t(`workType.${w.type}`)}`}{w.tradeName && ` · ${w.tradeName}`}{w.cancelReasonName && ` · ${w.cancelReasonName}`}</Text></Stack> },
    { accessor: 'status', title: t('common.status'), sortable: true, noWrap: true,
      export: [{ key: 'status' }, { key: 'holdReason', title: t('wo.holdReason') }],
      render: (w) => <Stack gap={2}><WoStatusBadge status={w.status} />{w.holdReason && <Text fz={11} c="dimmed">{t(`holdReason.${w.holdReason}`)}</Text>}</Stack> },
    { accessor: 'priority', title: t('priority.label'), sortable: true, noWrap: true, render: (w) => <PriorityBadge value={w.priority} /> },
    { accessor: 'type', title: t('workType.label'), sortable: true, noWrap: true, render: (w) => t(`workType.${w.type}`) },
    { accessor: 'trade', title: t('wo.trade'), noWrap: true, export: [{ key: 'tradeName' }], render: (w) => w.tradeName ?? '—' },
    { accessor: 'team', title: t('teams.team'), noWrap: true, export: [{ key: 'teamName' }], render: (w) => w.teamName ?? '—' },
    { accessor: 'symptom', title: t('codes.symptom'), noWrap: true, export: [{ key: 'symptomName' }], render: (w) => w.symptomName ?? '—' },
    { accessor: 'cause', title: t('codes.cause'), noWrap: true, export: [{ key: 'causeName' }], render: (w) => w.causeName ?? '—' },
    { accessor: 'remedy', title: t('codes.remedy'), noWrap: true, export: [{ key: 'remedyName' }], render: (w) => w.remedyName ?? '—' },
    ...(codeCheckOn ? [{ accessor: 'codeCheck', title: t('codeCheck.title'),
      export: [{ key: 'codeCheckStatus', title: t('codeCheck.title') }, { key: 'codeCheckReasons', title: t('codeCheck.reasons') }],
      render: (w: WorkOrderListItem) => <CodeCheckCell status={w.codeCheckStatus} reasons={w.codeCheckReasons} /> }] : []),
    { accessor: 'asset', title: terms.asset, sortable: true, width: 220,
      export: [{ key: 'assetNumber' }, { key: 'assetName', title: `${terms.asset} · ${t('common.name')}` }],
      render: (w) => w.assetId ? <Stack gap={0}><Text fz="sm" lineClamp={1}><CodeText>{w.assetNumber}</CodeText></Text><Text fz="xs" c="dimmed" lineClamp={1}>{w.assetName}</Text></Stack> : <Text fz="sm" c="dimmed" lineClamp={1}>{w.locationPath ?? w.siteName}</Text> },
    { accessor: 'group', title: t('groups.group'), noWrap: true, export: [{ key: 'groupNumber' }],
      render: (w) => w.groupId ? <Anchor component={Link} to={`/work-groups/${w.groupId}`} fz="sm" onClick={(e) => e.stopPropagation()}>{w.groupNumber}</Anchor> : '—' },
    { accessor: 'site', title: terms.site, sortable: true, noWrap: true, export: [{ key: 'siteName' }], render: (w) => w.siteName },
    { accessor: 'location', title: terms.location, width: 220, ellipsis: true, export: [{ key: 'locationPath' }], render: (w) => <span title={w.locationPath}>{w.locationPath ?? '—'}</span> },
    ...(mapsOn(me) ? [{ accessor: 'chainage', title: t('map.chainageKm'), noWrap: true, export: [{ key: 'chainage', title: t('map.chainageKm') }],
      render: (w: WorkOrderListItem) => w.chainage ?? '—' }] : []),
    { accessor: 'assignees', title: t('wo.assignees'), width: 180, render: (w) => <Text fz="sm" lineClamp={1} c={w.assignees.length ? undefined : 'dimmed'}>{w.assignees.join(', ') || t('wo.noAssignees')}</Text> },
    { accessor: 'dueDate', title: t('wo.due'), sortable: true, noWrap: true, export: [{ key: 'dueDate', title: t('wo.dueDate') }, { key: 'dueAt', title: t('wo.dueAt') }, { key: 'completionState', title: t('sla.completionState') }, { key: 'responseState', title: t('sla.responseState') }],
      render: (w) => (
        <Stack gap={0}>
          <SlaText deadline={w.dueAt ?? w.dueDate} state={w.completionState} />
          {w.responseState === 'Late' && <Text fz="xs" c="red">{t('sla.notStarted')}</Text>}
        </Stack>
      ) },
    { accessor: 'createdAt', title: t('wo.createdOn'), sortable: true, noWrap: true, render: (w) => fmtDate(w.createdAt) },
    { accessor: 'completedAt', title: t('wo.completedOn'), sortable: true, noWrap: true, render: (w) => fmtDate(w.completedAt) },
  ];
  const cols = useListColumns('work-orders', allColumns, { defaultHidden: ['type', 'trade', 'team', 'asset', 'group', 'site', 'location', 'completedAt', 'symptom', 'cause', 'remedy', 'chainage'],
    // The code check column shows by itself while the list is filtered on it.
    hiddenByDefault: (acc) => acc === 'codeCheck' && !p('codeCheck') });

  const chips: FilterDef[] = [
    { keys: ['search'], label: t('common.search') },
    { keys: ['siteId'], label: terms.site, format: ([v]) => h?.sites.find((s) => s.id === v)?.name ?? '…' },
    { keys: ['priority'], label: t('priority.label'), format: listText((v) => t(`priority.${v}`)) },
    { keys: ['type'], label: t('workType.label'), format: listText((v) => t(`workType.${v}`)) },
    { keys: ['tradeId'], label: t('wo.trade'), format: ([v]) => tradeOpts.find((o) => o.value === v)?.label ?? '…' },
    { keys: ['teamId'], label: t('teams.team'), format: ([v]) => teams?.find((x) => x.id === v)?.name ?? '…' },
    { keys: ['locationId'], label: terms.location, format: ([v]) => h?.locations.find((l) => l.id === v)?.name ?? '…' },
    { keys: ['assetId'], label: terms.asset, format: () => (filterAsset ? `${filterAsset.assetNumber} ${filterAsset.name}` : '…') },
    { keys: ['assetGroupId'], label: t('assetGroups.one'), format: ([v]) => groups?.find((g) => g.id === v)?.name ?? '…' },
    { keys: ['assigneeId'], label: t('wo.filterAssignee'), format: ([v]) => empOpts.find((o) => o.value === v)?.label ?? '…' },
    { keys: ['createdFrom', 'createdTo'], label: t('wo.createdBetween'), format: rangeText(fmtDate, t) },
    { keys: ['completedFrom'], label: t('wo.completedSince'), format: ([v]) => fmtDate(v) },
    { keys: ['completedTo'], label: t('wo.completedUntil'), format: ([v]) => fmtDate(v) },
    { keys: ['symptomId'], label: t('codes.symptom'), format: codeName(symptoms) },
    { keys: ['causeId'], label: t('codes.cause'), format: codeName(causes) },
    { keys: ['remedyId'], label: t('codes.remedy'), format: codeName(remedies) },
    { keys: ['inFailureTree'], label: t('codes.inFailureTree'), format: () => t('common.yes') },
    { keys: ['codeCheck'], label: t('codeCheck.title'), format: ([v]) => ((CODE_CHECK_FILTERS as readonly string[]).includes(v) ? t(`codeCheck.filter.${v}`) : v) },
    { keys: ['dueFrom', 'dueTo'], label: t('wo.dueBetween'), format: rangeText(fmtDate, t) },
    { keys: ['source'], label: t('wo.source'), format: ([v]) => sources[v] ?? v },
    { keys: ['cancelReasonId'], label: t('wo.cancelReason'), format: ([v]) => lookupName(cancelReasons, v) },
    { keys: ['onlyWhenStopped'], label: t('accessWindows.onlyWhenStopped'), format: () => t('common.yes') },
    { keys: ['groupId'], label: t('groups.group'), format: () => data?.items.find((w) => w.groupId === p('groupId'))?.groupNumber ?? '…' },
  ];

  // ---- side panel (0.29.3, ruling P5): on wide screens a row click selects the row and shows it beside the list ----
  const [panelId, setPanelId] = useState<string | null>(null);
  const { width } = useViewportSize();
  const wide = rowClickOpensPanel(width);
  const showPanel = wide && panelId !== null;
  const [density, setDensityState] = useState<RowDensity>(rowDensity);
  const changeDensity = (d: RowDensity) => { setDensityState(d); setRowDensity(d); };

  // ---- bulk actions ----
  const canBulkStatus = can(P.woExecute);
  const canBulkEdit = can(P.woEdit);
  // "Codes are right" for many jobs at once (0.31.0), on the list of jobs still to check, for people who may close work.
  const canBulkConfirm = can(P.woClose) && p('codeCheck') === 'flagged';
  const canSelect = canBulkStatus || canBulkEdit || canBulkConfirm;
  const [selected, setSelected] = useState<WorkOrderListItem[]>([]);
  // Ticked rows belong to the list on screen: changing its filters, tab or sort starts a new selection.
  const selectionKey = JSON.stringify(listQuery);
  // The side panel follows the same rule: it shows a row of the list on screen, so a new list closes it.
  useEffect(() => { setSelected([]); setPanelId(null); }, [selectionKey]);
  const [statusTarget, setStatusTarget] = useState<WorkOrderStatus | null>(null);
  const [cancelReasonId, setCancelReasonId] = useState<string | null>(null);
  const [statusNote, setStatusNote] = useState('');
  const noteRule = statusTarget ? (statusTarget === 'OnHold' && (me?.tenant.settings.commentRequiredFor ?? []).includes('hold') ? 'hold'
    : statusTarget === 'Cancelled' && (me?.tenant.settings.commentRequiredFor ?? []).includes('cancel') ? 'cancel' : null) : null;
  const activeReasons = (cancelReasons ?? []).filter((x) => x.isActive);
  const [holdReason, setHoldReason] = useState<HoldReason | null>(null);
  const [notes, setNotes] = useState('');
  const [costCentreOpen, setCostCentreOpen] = useState(false);
  const [techOpen, setTechOpen] = useState(false);
  const [techs, setTechs] = useState<string[]>([]);
  const bulk = useMutation({
    mutationFn: (body: BulkBody) => post<BulkResult>('/work-orders/bulk', { ids: selected.map((s) => s.id), ...body }),
    onSuccess: (r) => {
      showBulkResult(t, r);
      setSelected([]); setStatusTarget(null); setTechOpen(false); setTechs([]); setNotes(''); setHoldReason(null);
      void qc.invalidateQueries({ queryKey: ['work-orders'] });
      void qc.invalidateQueries({ queryKey: ['work-order'] });
    },
    onError: notifyError,
  });
  const confirmCodes = useMutation({
    mutationFn: () => post<{ confirmed: number; skipped: BulkResult['skipped'] }>('/work-orders/code-check/confirm', { ids: selected.map((s) => s.id) }),
    onSuccess: (r) => {
      showBulkResult(t, { updated: r.confirmed, skipped: r.skipped });
      setSelected([]);
      void qc.invalidateQueries({ queryKey: ['work-orders'] });
      void qc.invalidateQueries({ queryKey: ['work-order'] });
    },
    onError: notifyError,
  });
  // Statuses that need more (a reason, notes) or can't be taken back lightly (closing, cancelling) ask first.
  const pickStatus = (s: WorkOrderStatus) => (['OnHold', 'Completed', 'Closed', 'Cancelled'].includes(s) ? setStatusTarget(s) : bulk.mutate({ status: { status: s } }));
  // Esc closes the side panel (a dialog's own Esc closes the dialog first).
  const dialogOpen = statusTarget !== null || techOpen || costCentreOpen;
  useHotkeys([['Escape', () => { if (!dialogOpen) setPanelId(null); }]]);
  const statusOptions = BULK_STATUSES.filter((s) => can(P.woClose) || (s !== 'Closed' && s !== 'Cancelled'));

  return (
    <>
      <PageHeader title={t('wo.title')} subtitle={t('wo.subtitle')}
        actions={can(P.woCreate) && <Button data-help="wo.list.new" leftSection={<IconPlus size={16} />} component={Link} to="/work-orders/new">{t('wo.new')}</Button>} />
      <Tabs value={tab} onChange={(v) => set({ tab: v === 'active' ? null : v })} mb="xs">
        <Tabs.List>
          {WO_TABS.map((x) => (
            <Tabs.Tab key={x.key} value={x.key} rightSection={<Badge size="xs" variant="default" circle={count(x.statuses) < 10}>{count(x.statuses)}</Badge>}>
              {x.key === 'active' ? t('wo.active') : x.key === 'all' ? t('wo.all') : t(`woStatus.${x.key}`)}
            </Tabs.Tab>
          ))}
        </Tabs.List>
      </Tabs>
      <Card p="sm" mb="sm">
        <Group data-help="wo.list.filters" gap="xs" align="flex-end" wrap="wrap">
          <TextInput data-help="wo.list.search" placeholder={t('wo.searchPlaceholder')} leftSection={<IconSearch size={16} />} value={lp.search} onChange={(e) => lp.setSearch(e.currentTarget.value)} w={{ base: '100%', sm: 240 }} />
          <SegmentedControl value={view} onChange={(v) => set({ view: v === 'everyone' ? null : v })} data={[
            { value: 'everyone', label: t('wo.all') }, { value: 'mine', label: t('wo.mine') }, { value: 'unassigned', label: t('wo.unassigned') },
            { value: 'overdue', label: `${t('sla.lateFilter')}${summary?.overdue ? ` (${summary.overdue})` : ''}` },
            { value: 'dueSoon', label: t('sla.dueSoonFilter') }, { value: 'responseLate', label: t('sla.notStartedFilter') },
          ]} />
          <Box w={{ base: '100%', xs: 180 }}>{place.site}</Box>
          <MultiSelect placeholder={p('priority') ? undefined : t('priority.label')} data={listItems('priority', t, null, true)}
            value={p('priority') ? p('priority').split(',') : []} onChange={(v) => set({ priority: v.join(',') || null })} clearable w={{ base: '100%', xs: 170 }} />
          <MultiSelect placeholder={p('type') ? undefined : t('workType.label')} data={listItems('workType', t, null, true)}
            value={p('type') ? p('type').split(',') : []} onChange={(v) => set({ type: v.join(',') || null })} clearable w={{ base: '100%', xs: 170 }} />
          <Select placeholder={t('wo.trade')} data={tradeOpts} value={p('tradeId') || null} onChange={(v) => set({ tradeId: v })} clearable w={{ base: '100%', xs: 160 }} />
          <Button variant={moreOpen ? 'light' : 'default'} leftSection={<IconAdjustmentsHorizontal size={16} />} onClick={more.toggle} aria-expanded={moreOpen}
            rightSection={extraCount ? <Badge size="xs" circle>{extraCount}</Badge> : null}>{t('wo.moreFilters')}</Button>
          {filtersActive && <Tooltip label={t('common.clear')}><ActionIcon variant="default" size="lg" aria-label={t('common.clear')}
            onClick={() => lp.replaceAll(new URLSearchParams(Object.entries({ tab: tab !== 'active' ? tab : '', view: view !== 'everyone' ? view : '' }).filter(([, v]) => v)).toString())}>
            <IconFilterOff size={16} /></ActionIcon></Tooltip>}
          <Group gap={6} ms="auto">
            <ListTools list="work-orders" lp={lp} cols={cols} exportPath="/work-orders/export" exportQuery={listQuery} total={data?.total} density={density} onDensity={changeDensity} />
          </Group>
        </Group>
        <Collapse in={moreOpen}>
          <SimpleGrid cols={{ base: 1, sm: 2, lg: 4 }} mt="sm" spacing="xs">
            {place.location}
            {place.asset}
            <Select label={t('assetGroups.one')} placeholder={t('common.all')} data={groupData(groups, null, p('assetGroupId') || null)} value={p('assetGroupId') || null}
              onChange={(v) => set({ assetGroupId: v })} clearable searchable />
            <Select label={t('wo.filterAssignee')} placeholder={t('common.all')} data={empOpts} value={p('assigneeId') || null} onChange={(v) => set({ assigneeId: v })} clearable searchable />
            <Select label={t('teams.team')} placeholder={t('common.all')} data={teamOptions(teams, p('teamId'))} value={p('teamId') || null} onChange={(v) => set({ teamId: v })} clearable searchable />
            <Select label={t('wo.source')} placeholder={t('common.all')} value={p('source') || null} onChange={(v) => set({ source: v })} clearable
              data={[{ value: 'pm', label: t('wo.sourcePm') }, { value: 'request', label: t('wo.sourceRequest') }, { value: 'direct', label: t('wo.sourceDirect') }]} />
            <Select label={t('wo.cancelReason')} placeholder={t('common.all')} data={(cancelReasons ?? []).map((x) => ({ value: x.id, label: pick(x.name, x.nameAr) }))}
              value={p('cancelReasonId') || null} onChange={(v) => set({ cancelReasonId: v })} clearable />
            <Select label={t('codes.symptom')} placeholder={t('common.all')} data={codeFilter(symptoms)} value={p('symptomId') || null} onChange={(v) => set({ symptomId: v })} clearable searchable />
            <Select label={t('codes.cause')} placeholder={t('common.all')} data={codeFilter(causes)} value={p('causeId') || null} onChange={(v) => set({ causeId: v })} clearable searchable />
            <Select label={t('codes.remedy')} placeholder={t('common.all')} data={codeFilter(remedies)} value={p('remedyId') || null} onChange={(v) => set({ remedyId: v })} clearable searchable />
            <Select label={t('accessWindows.onlyWhenStopped')} placeholder={t('common.all')} data={[{ value: 'true', label: t('common.yes') }]}
              value={p('onlyWhenStopped') || null} onChange={(v) => set({ onlyWhenStopped: v })} clearable />
            {codeCheckOn && <Select label={t('codeCheck.title')} placeholder={t('common.all')} value={p('codeCheck') || null} onChange={(v) => set({ codeCheck: v })} clearable
              data={CODE_CHECK_FILTERS.map((v) => ({ value: v, label: t(`codeCheck.filter.${v}`) }))} />}
            <DatePickerInput type="range" label={t('wo.createdBetween')} placeholder={t('common.all')} clearable valueFormat="DD MMM YYYY" allowSingleDateInRange
              value={[p('createdFrom') || null, p('createdTo') || null]} onChange={([a, b]) => set({ createdFrom: isoDay(a), createdTo: isoDay(b) })} />
            <DatePickerInput type="range" label={t('wo.dueBetween')} placeholder={t('common.all')} clearable valueFormat="DD MMM YYYY" allowSingleDateInRange
              value={[p('dueFrom') || null, p('dueTo') || null]} onChange={([a, b]) => set({ dueFrom: isoDay(a), dueTo: isoDay(b) })} />
          </SimpleGrid>
          {extraCount > 0 && <Group justify="flex-end" mt="xs"><Button variant="subtle" size="xs" onClick={() => set(Object.fromEntries(EXTRA_FILTERS.map((k) => [k, null])))}>{t('wo.clearFilters')}</Button></Group>}
        </Collapse>
        <FilterChips defs={chips} p={p} set={set} />
        {p('assetId') && <Text fz="xs" c="dimmed" mt={6}>{t('wo.assetFilterHint')}</Text>}
      </Card>
      <BulkBar count={selected.length} onClear={() => setSelected([])}>
        {canBulkStatus && (
          <Menu><Menu.Target><Button size="xs" variant="white" leftSection={<IconArrowsExchange size={14} />} loading={bulk.isPending}>{t('list.setStatus')}</Button></Menu.Target>
            <Menu.Dropdown>{statusOptions.map((s) => <Menu.Item key={s} onClick={() => pickStatus(s)}>{t(`woStatus.${s}`)}</Menu.Item>)}</Menu.Dropdown></Menu>
        )}
        {canBulkEdit && (
          <Menu><Menu.Target><Button size="xs" variant="white" leftSection={<IconFlag size={14} />}>{t('list.setPriority')}</Button></Menu.Target>
            <Menu.Dropdown>{listItems('priority', t).map((x) => <Menu.Item key={x.value} onClick={() => bulk.mutate({ priority: x.value as WorkPriority })}>{x.label}</Menu.Item>)}</Menu.Dropdown></Menu>
        )}
        {canBulkEdit && <Button size="xs" variant="white" leftSection={<IconUserPlus size={14} />} onClick={() => setTechOpen(true)}>{t('list.addTechnicians')}</Button>}
        {canBulkEdit && <Button size="xs" variant="white" leftSection={<IconCoin size={14} />} onClick={() => setCostCentreOpen(true)}>{t('costCentres.change')}</Button>}
        {canBulkConfirm && <Button size="xs" variant="white" leftSection={<IconChecks size={14} />} loading={confirmCodes.isPending} onClick={() => confirmCodes.mutate()}>{t('codeCheck.confirm')}</Button>}
      </BulkBar>
      <ChangeCostCentreModal ids={selected.map((s) => s.id)} opened={costCentreOpen} onClose={() => setCostCentreOpen(false)} onDone={() => { setSelected([]); void qc.invalidateQueries({ queryKey: ['work-order'] }); }} />
      <Flex align="flex-start" gap="md">
        <Card p={0} style={{ flex: 1, minWidth: 0 }}>
          <DataTable<WorkOrderListItem>
            minHeight={260} withTableBorder={false} highlightOnHover striped verticalSpacing={density === 'compact' ? 4 : 'xs'} fetching={isFetching} records={data?.items ?? []} columns={cols.columns}
            noRecordsText={t('wo.emptyTitle')} totalRecords={data?.total ?? 0} recordsPerPage={lp.pageSize} page={lp.page} onPageChange={(n) => set({ page: String(n) })}
            recordsPerPageOptions={[25, 50, 100]} recordsPerPageLabel={t('common.perPage')} onRecordsPerPageChange={(n) => set({ pageSize: String(n) })}
            sortStatus={lp.sort} onSortStatusChange={lp.setSort}
            selectedRecords={canSelect ? selected : undefined} onSelectedRecordsChange={canSelect ? setSelected : undefined}
            getRecordSelectionCheckboxProps={(_, i) => ({ 'aria-label': `Select record ${i + 1}`, ...helpFirst(i, 'wo.list.select-first') } as CheckboxProps)}
            rowClassName={(r) => (showPanel && r.id === panelId ? 'clickable-row cmx-row-selected' : 'clickable-row')}
            onRowClick={({ record }) => (wide ? setPanelId(record.id) : navigate(`/work-orders/${record.id}`))}
            paginationText={({ from, to, totalRecords }) => `${from}–${to} / ${totalRecords}`}
          />
        </Card>
        {showPanel && <WorkOrderSidePanel id={panelId} onClose={() => setPanelId(null)} />}
      </Flex>

      <Modal opened={statusTarget !== null} onClose={() => setStatusTarget(null)} size="md"
        title={t('list.statusTitle', { count: selected.length })}>
        <Stack>
          <Text fz="sm" c="dimmed">{t('list.statusHint')}</Text>
          {statusTarget === 'OnHold' && <Select label={t('wo.holdReason')} required data={HOLD_REASONS.map((r) => ({ value: r, label: t(`holdReason.${r}`) }))}
            value={holdReason} onChange={(v) => setHoldReason(v as HoldReason | null)} />}
          {statusTarget === 'Cancelled' && activeReasons.length > 0 && <Select label={t('wo.cancelReason')} required data={activeReasons.map((x) => ({ value: x.id, label: x.name }))}
            value={cancelReasonId} onChange={setCancelReasonId} />}
          {(statusTarget === 'OnHold' || statusTarget === 'Cancelled') && <Textarea label={t('wo.note')} required={!!noteRule} autosize minRows={2} value={statusNote} onChange={(e) => setStatusNote(e.currentTarget.value)} />}
          {(statusTarget === 'Closed' || statusTarget === 'Cancelled') && <Text fz="sm" c="orange">{t('list.statusConfirm', { count: selected.length, status: t(`woStatus.${statusTarget}`).toLowerCase() })}</Text>}
          {statusTarget === 'Completed' && <Textarea label={t('list.completionNotesShared')} autosize minRows={3} value={notes} onChange={(e) => setNotes(e.currentTarget.value)} />}
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setStatusTarget(null)}>{t('common.cancel')}</Button>
            <Button loading={bulk.isPending} disabled={(statusTarget === 'OnHold' && !holdReason) || (statusTarget === 'Cancelled' && activeReasons.length > 0 && !cancelReasonId) || (!!noteRule && !statusNote.trim())}
              onClick={() => statusTarget && bulk.mutate({ status: { status: statusTarget, holdReason, completionNotes: notes.trim() || null, cancelReasonId: statusTarget === 'Cancelled' ? cancelReasonId : null, note: statusNote.trim() || null } })}>
              {statusTarget ? t(`woStatus.${statusTarget}`) : ''}
            </Button>
          </Group>
        </Stack>
      </Modal>

      <Modal opened={techOpen} onClose={() => setTechOpen(false)} size="md" title={t('list.techniciansTitle', { count: selected.length })}>
        <Stack>
          <Text fz="sm" c="dimmed">{t('list.techniciansHint')}</Text>
          <EmployeePicker label={t('wo.assignees')} value={techs} onChange={setTechs} siteId={p('siteId') || null} />
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setTechOpen(false)}>{t('common.cancel')}</Button>
            <Button loading={bulk.isPending} disabled={techs.length === 0} onClick={() => bulk.mutate({ addAssigneeIds: techs })}>{t('list.addTechnicians')}</Button>
          </Group>
        </Stack>
      </Modal>
    </>
  );
}
