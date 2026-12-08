import { useEffect, useState } from 'react';
import { ActionIcon, Anchor, Badge, Button, Card, Checkbox, Group, NumberInput, Progress, Select, Stack, Tabs, Text, TextInput, Tooltip, Alert, type CheckboxProps } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconFilterOff, IconPlus, IconSearch, IconShoppingCartPlus } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { helpFirst } from '@/help/shell/anchor';
import { PO_STATUSES, type Paged, type PoListItem, type ProposalItem, type SupplierLookup } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { useHierarchy } from '@/components/LocationPicker';
import { PoStatusBadge } from '@/components/InventoryBadges';
import { fmtDate, fmtPrice, fmtQty, notifyError, notifySuccess } from '@/components/utils';
import { FilterChips, ListTools, useListColumns, useListParams, type FilterDef, type ListColumn } from '@/components/list';
import { apiQuery, PO_VIEWS } from '@/components/list/apiQueries';
import { RequestsTab } from './RequestsTab';
import { CompaniesTab } from './CompaniesTab';
import { draftFromShortages, proposalMode, proposalTotals } from './purchaseRequests';
import { packsFor } from './packs';
import { CodeText } from '@/components/CodeText';
import { StatusChip } from '@/components/StatusChip';

export function PurchasingPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const orders = can(P.purchasingView);
  const requests = can(P.purchasingRequest) || can(P.purchasingApproveRequests) || orders;
  const { tab: raw = orders ? 'orders' : 'requests' } = useParams();
  const tab = raw === 'suppliers' ? 'companies' : raw; // the old address of Companies (before 0.17.0)
  return (
    <>
      <PageHeader title={t('po.title')} subtitle={t('po.subtitle')}
        actions={<Group gap="xs">
          {can(P.purchasingRequest) && <Button data-help="pur.new-request" variant={can(P.purchasingCreate) ? 'default' : 'filled'} leftSection={<IconPlus size={16} />} component={Link} to="/purchasing/requests/new">{t('pr.new')}</Button>}
          {can(P.purchasingCreate) && <Button data-help="pur.new-order" leftSection={<IconPlus size={16} />} component={Link} to="/purchasing/orders/new">{t('po.new')}</Button>}
        </Group>} />
      <Tabs value={tab} onChange={(v) => navigate(v === 'orders' ? '/purchasing' : `/purchasing/${v}`)} mb="md" keepMounted={false}>
        <Tabs.List data-help="pur.tabs">
          {orders && <Tabs.Tab value="orders">{t('po.tabs.orders')}</Tabs.Tab>}
          {requests && <Tabs.Tab value="requests">{t('po.tabs.requests')}</Tabs.Tab>}
          {can(P.inventoryView) && <Tabs.Tab value="proposal">{t('po.tabs.proposal')}</Tabs.Tab>}
          {orders && <Tabs.Tab value="companies">{t('po.tabs.companies')}</Tabs.Tab>}
        </Tabs.List>
      </Tabs>
      {tab === 'orders' && orders && <OrdersTab />}
      {tab === 'requests' && requests && <RequestsTab />}
      {tab === 'proposal' && <ProposalTab />}
      {tab === 'companies' && orders && <CompaniesTab />}
    </>
  );
}

function OrdersTab() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { terms, can } = useAuth();
  const lp = useListParams<PoListItem>({ sort: 'orderDate', dir: 'desc' });
  const { p, set } = lp;
  const view = p('view') || 'open';
  const listQuery = apiQuery('purchase-orders', lp.params, can);
  const { data, isFetching } = useQuery({
    queryKey: ['purchase-orders', listQuery, lp.page, lp.pageSize], placeholderData: (prev) => prev,
    queryFn: () => get<Paged<PoListItem>>('/purchase-orders', { ...listQuery, page: lp.page, pageSize: lp.pageSize }),
  });
  const { data: suppliers } = useQuery({ queryKey: ['suppliers', 'lookup'], queryFn: () => get<SupplierLookup[]>('/suppliers/lookup') });
  const { data: h } = useHierarchy();
  const { data: orderTypes } = useQuery({ queryKey: ['order-types'], queryFn: () => get<{ id: string; code: string; name: string; isActive: boolean }[]>('/order-types') });
  const filtersActive = ['search', 'supplierId', 'siteId', 'overdue', 'orderTypeId'].some((k) => p(k));
  const allColumns: ListColumn<PoListItem>[] = [
    { accessor: 'number', title: t('po.number'), sortable: true, noWrap: true,
      render: (x, i) => <Anchor {...helpFirst(i, 'pur.orders.first')} component={Link} to={`/purchasing/orders/${x.id}`} fw={600} fz="sm" onClick={(e) => e.stopPropagation()}><CodeText>{x.number}</CodeText></Anchor> },
    { accessor: 'supplier', title: t('po.supplier'), sortable: true, width: 260, export: [{ key: 'supplierName' }, { key: 'siteName', title: terms.site }, { key: 'requestedBy', title: t('po.requestedBy') }],
      render: (x) => <Stack gap={0}><Text fz="sm" lineClamp={1}>{x.supplierName}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{x.siteName}{x.requestedBy && ` · ${x.requestedBy}`}</Text></Stack> },
    { accessor: 'status', title: t('common.status'), sortable: true, noWrap: true, render: (x) => <PoStatusBadge status={x.status} /> },
    { accessor: 'orderDate', title: t('po.orderDate'), sortable: true, noWrap: true, render: (x) => fmtDate(x.orderDate) },
    { accessor: 'expectedDate', title: t('po.expected'), sortable: true, noWrap: true,
      render: (x) => <Group gap={4} wrap="nowrap"><Text fz="sm" c={x.isOverdue ? 'red' : undefined} fw={x.isOverdue ? 600 : undefined}>{fmtDate(x.expectedDate)}</Text>{x.isOverdue && <Badge size="xs" color="red" variant="filled">{t('wo.overdueBadge')}</Badge>}</Group> },
    { accessor: 'received', title: t('po.received'), width: 130, export: [{ key: 'receivedPercent', title: `${t('po.received')} %` }], render: (x) => x.status === 'Draft' || x.status === 'Submitted' || x.status === 'Cancelled' ? <Text fz="sm" c="dimmed">—</Text>
      : <Group gap={6} wrap="nowrap"><Progress value={x.receivedPercent} size="sm" w={60} color={x.receivedPercent >= 100 ? 'teal' : 'blue'} /><Text fz="xs" c="dimmed">{x.receivedPercent}%</Text></Group> },
    { accessor: 'total', title: t('po.total'), textAlign: 'right', noWrap: true, export: [{ key: 'total' }, { key: 'currency', title: t('po.currency') }], render: (x) => fmtPrice(x.total, x.currency) },
    { accessor: 'site', title: terms.site, noWrap: true, export: [{ key: 'siteName' }], render: (x) => x.siteName },
    { accessor: 'requestedBy', title: t('po.requestedBy'), noWrap: true, render: (x) => x.requestedBy ?? '—' },
    { accessor: 'lines', title: t('po.lines'), textAlign: 'right', noWrap: true },
    { accessor: 'orderType', title: t('approvals.orderType'), noWrap: true, export: [{ key: 'orderTypeName' }], render: (x) => x.orderTypeName ?? '—' },
  ];
  const cols = useListColumns('purchase-orders', allColumns, { defaultHidden: ['site', 'requestedBy', 'lines', 'orderType'] });
  const chips: FilterDef[] = [
    { keys: ['search'], label: t('common.search') },
    { keys: ['supplierId'], label: t('po.supplier'), format: ([v]) => suppliers?.find((x) => x.id === v)?.name ?? '…' },
    { keys: ['siteId'], label: terms.site, format: ([v]) => h?.sites.find((x) => x.id === v)?.name ?? '…' },
    { keys: ['overdue'], label: t('po.overdueOnly'), format: () => t('common.yes') },
    { keys: ['orderTypeId'], label: t('approvals.orderType'), format: ([v]) => orderTypes?.find((x) => x.id === v)?.name ?? '…' },
  ];
  return (
    <>
      <Card p="sm" mb="md">
        <Group gap="xs" wrap="wrap">
          <TextInput data-help="pur.orders.search" placeholder={t('po.searchPlaceholder')} leftSection={<IconSearch size={16} />} value={lp.search} onChange={(e) => lp.setSearch(e.currentTarget.value)} w={{ base: '100%', sm: 240 }} />
          <Select placeholder={t('po.supplier')} data={(suppliers ?? []).map((x) => ({ value: x.id, label: x.name }))} value={p('supplierId') || null} onChange={(v) => set({ supplierId: v })} clearable searchable w={{ base: '100%', xs: 200 }} />
          <Select placeholder={terms.site} data={(h?.sites ?? []).map((x) => ({ value: x.id, label: x.name }))} value={p('siteId') || null} onChange={(v) => set({ siteId: v })} clearable w={{ base: '100%', xs: 180 }} />
          <Select placeholder={t('approvals.orderType')} data={(orderTypes ?? []).map((x) => ({ value: x.id, label: x.name }))} value={p('orderTypeId') || null} onChange={(v) => set({ orderTypeId: v })} clearable w={{ base: '100%', xs: 150 }} />
          <Checkbox label={t('po.overdueOnly')} checked={!!p('overdue')} onChange={(e) => set({ overdue: e.currentTarget.checked ? 'true' : null })} />
          {filtersActive && <Tooltip label={t('common.clear')}><ActionIcon variant="default" size="lg" aria-label={t('common.clear')}
            onClick={() => lp.replaceAll(view !== 'open' ? `view=${view}` : '')}><IconFilterOff size={16} /></ActionIcon></Tooltip>}
          <Group gap={6} ms="auto">
            <ListTools list="purchase-orders" lp={lp} cols={cols} exportPath="/purchase-orders/export" exportQuery={listQuery} total={data?.total} />
          </Group>
        </Group>
        <FilterChips defs={chips} p={p} set={set} />
      </Card>
      <Tabs value={view} onChange={(v) => set({ view: v === 'open' ? null : v })} mb="sm" variant="pills" radius="xl">
        <Tabs.List>{PO_VIEWS.map((v) => <Tabs.Tab key={v.key} value={v.key}>{t(`po.views.${v.key}`)}</Tabs.Tab>)}</Tabs.List>
      </Tabs>
      <Card p={0}>
        <DataTable<PoListItem>
          minHeight={260} withTableBorder={false} highlightOnHover striped verticalSpacing="xs" fetching={isFetching} records={data?.items ?? []} columns={cols.columns}
          noRecordsText={t('po.empty')} totalRecords={data?.total ?? 0} recordsPerPage={lp.pageSize} page={lp.page} onPageChange={(n) => set({ page: String(n) })}
          recordsPerPageOptions={[25, 50, 100]} recordsPerPageLabel={t('common.perPage')} onRecordsPerPageChange={(n) => set({ pageSize: String(n) })}
          sortStatus={lp.sort} onSortStatusChange={lp.setSort}
          rowClassName={() => 'clickable-row'} onRowClick={({ record }) => navigate(`/purchasing/orders/${record.id}`)}
          paginationText={({ from, to, totalRecords }) => `${from}–${to} / ${totalRecords}`}
        />
      </Card>
    </>
  );
}

function ProposalTab() {
  const { t } = useTranslation();
  const { can, me, terms } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [siteId, setSiteId] = useState<string | null>(null);
  const { data: h } = useHierarchy();
  const { data, isFetching } = useQuery({ queryKey: ['proposal', siteId], queryFn: () => get<ProposalItem[]>('/inventory/proposal', { siteId }) });
  const { data: suppliers } = useQuery({ queryKey: ['suppliers', 'lookup'], queryFn: () => get<SupplierLookup[]>('/suppliers/lookup') });
  const key = (r: ProposalItem) => `${r.partId}|${r.storeId}`;
  const [selected, setSelected] = useState<ProposalItem[]>([]);
  const [edits, setEdits] = useState<Record<string, { qty?: number; supplierId?: string | null }>>({});
  const [busy, setBusy] = useState(false);
  const mode = proposalMode(can(P.purchasingCreate), can(P.purchasingRequest));
  const picking = mode !== 'view';
  useEffect(() => { setSelected([]); setEdits({}); }, [data]);
  const qty = (r: ProposalItem) => edits[key(r)]?.qty ?? r.suggestedQuantity;
  const sup = (r: ProposalItem) => (edits[key(r)] && 'supplierId' in edits[key(r)] ? edits[key(r)].supplierId : r.preferredSupplierId) ?? null;
  const missingSupplier = selected.filter((r) => !sup(r));
  // The chosen supplier's catalogue row (0.18.0): its whole packs and price; without one, pieces at today's price.
  const option = (r: ProposalItem) => r.catalogue?.find((c) => c.supplierId === sup(r));
  const value = (r: ProposalItem) => {
    const c = option(r);
    return c && c.packPrice != null ? packsFor(qty(r), c.packSize, c.minPacks) * c.packPrice * (1 - c.discountPercent / 100) : qty(r) * r.unitPrice;
  };
  const currencyOf = (r: ProposalItem) => option(r)?.packPrice != null ? option(r)!.currency : currency;
  // One total per currency: there is no exchange rate to add them with (0.29.1).
  const totals = proposalTotals(selected.map((r) => ({ amount: value(r), currency: currencyOf(r) })));
  const groups = new Set(selected.map((r) => `${sup(r)}|${r.siteId}`)).size;
  // People who may ask but not order (0.16.0): the chosen lines become draft purchase requests, one per site.
  const requestIt = async () => {
    setBusy(true);
    try {
      const drafts = draftFromShortages(selected.map((r) => ({ partId: r.partId, storeId: r.storeId, siteId: r.siteId, short: qty(r), description: r.partName, unitOfMeasure: r.unitOfMeasure })));
      const price = new Map(selected.map((r) => [`${r.partId}|${r.storeId}`, r.unitPrice]));
      const made: { id: string; number: string }[] = [];
      for (const d of drafts)
        made.push(await post<{ id: string; number: string }>('/purchase-requests', { siteId: d.siteId,
          lines: d.lines.map((l) => ({ ...l, estimatedUnitPrice: price.get(`${l.partId}|${l.storeId}`) ?? null })) }));
      notifySuccess(t('pr.requestsCreated', { count: made.length, numbers: made.map((m) => m.number).join(', ') }));
      await qc.invalidateQueries({ queryKey: ['purchase-requests'] });
      if (made.length === 1) navigate(`/purchasing/requests/${made[0].id}`);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  const create = async () => {
    setBusy(true);
    try {
      const res = await post<{ id: string; number: string; supplier: string; lines: number }[]>('/purchase-orders/from-proposal', {
        lines: selected.map((r) => ({ partId: r.partId, storeId: r.storeId, quantity: qty(r), unitPrice: r.unitPrice, supplierId: sup(r) })),
      });
      notifySuccess(t('po.proposalCreated', { count: res.length, numbers: res.map((r) => r.number).join(', ') }));
      await qc.invalidateQueries({ queryKey: ['proposal'] });
      await qc.invalidateQueries({ queryKey: ['purchase-orders'] });
      if (res.length === 1) navigate(`/purchasing/orders/${res[0].id}`);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <>
      <Card p="sm" mb="md">
        <Group gap="xs" wrap="wrap">
          <Select placeholder={terms.site} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId} onChange={setSiteId} clearable w={220} />
          <Text fz="sm" c="dimmed" style={{ flex: '1 1 300px' }}>{t(mode === 'request' ? 'po.proposalHintRequest' : 'po.proposalHint')}</Text>
          {mode === 'order' && <Button data-help="pur.proposal.order" leftSection={<IconShoppingCartPlus size={16} />} disabled={!selected.length || missingSupplier.length > 0} loading={busy} onClick={create}>
            {selected.length ? t('po.createOrders', { count: groups }) : t('po.selectLines')}</Button>}
          {mode === 'request' && <Button leftSection={<IconShoppingCartPlus size={16} />} disabled={!selected.length} loading={busy} onClick={requestIt}>
            {t('pr.requestSelected', { count: selected.length })}</Button>}
        </Group>
        {selected.length > 0 && <Stack gap={0} mt="xs" aria-label={t('po.proposalTotals')}>
          {totals.map((x) => <Text key={x.currency} fz="sm" fw={600}>{t('po.proposalTotal', { currency: x.currency, amount: fmtPrice(x.amount, x.currency) })}</Text>)}
        </Stack>}
        {mode === 'order' && missingSupplier.length > 0 && <Alert color="orange" mt="sm" p="xs">{t('po.chooseSupplierFor', { parts: missingSupplier.map((r) => r.partNumber).join(', ') })}</Alert>}
      </Card>
      <Card p={0}>
        <DataTable<ProposalItem>
          minHeight={220} withTableBorder={false} striped verticalSpacing={6} fetching={isFetching} records={data ?? []} idAccessor={key}
          selectedRecords={picking ? selected : undefined} onSelectedRecordsChange={picking ? setSelected : undefined}
          getRecordSelectionCheckboxProps={(_, i) => ({ 'aria-label': `Select record ${i + 1}`, ...helpFirst(i, 'pur.proposal.tick') } as CheckboxProps)}
          noRecordsText={t('po.proposalEmpty')}
          columns={[
            { accessor: 'partNumber', title: t('inv.part'), width: 260, render: (r) => <Stack gap={0}>
              <Group gap={6} wrap="nowrap"><Anchor component={Link} to={`/inventory/parts/${r.partId}`} fz="sm" fw={600}>{r.partNumber}</Anchor>
                {r.isCritical && <StatusChip tone="stopped" label={t('inv.critical')} />}</Group><Text fz="xs" c="dimmed" lineClamp={1}>{r.partName}</Text></Stack> },
            { accessor: 'storeCode', title: t('inv.store'), noWrap: true },
            { accessor: 'quantityOnHand', title: t('inv.onHand'), textAlign: 'right', noWrap: true,
              render: (r) => <Text fz="sm" fw={600} c={r.quantityOnHand <= 0 ? 'red' : r.belowMinimum ? 'orange' : undefined}>{fmtQty(r.quantityOnHand)} {r.unitOfMeasure}</Text> },
            { accessor: 'reserved', title: t('plan.reserved'), textAlign: 'right', noWrap: true, render: (r) => r.reserved ? fmtQty(r.reserved) : '—' },
            { accessor: 'available', title: t('plan.available'), textAlign: 'right', noWrap: true, render: (r) => <Text fz="sm" c={r.available < 0 ? 'red' : undefined}>{fmtQty(r.available)}</Text> },
            { accessor: 'levels', title: t('po.minReorderMax'), noWrap: true, render: (r) => <Text fz="sm" c="dimmed">{fmtQty(r.minLevel)} / {fmtQty(r.reorderLevel)} / {fmtQty(r.maxLevel)}</Text> },
            { accessor: 'onOrder', title: t('inv.onOrder'), textAlign: 'right', render: (r) => r.onOrder ? fmtQty(r.onOrder) : '—' },
            { accessor: 'qty', title: t('po.orderQty'), width: 130, render: (r, i) => { const c = option(r); return <Stack gap={2}>
              <NumberInput {...helpFirst(i, 'pur.proposal.qty')} size="xs" min={0} decimalScale={3} value={qty(r)} aria-label={`${t('po.orderQty')} ${r.partNumber}`}
                onClick={(e) => e.stopPropagation()} onChange={(v) => setEdits((x) => ({ ...x, [key(r)]: { ...x[key(r)], qty: Number(v) || 0 } }))} />
              {c && c.packSize !== 1 && <Text fz="xs" c="dimmed">→ {fmtQty(packsFor(qty(r), c.packSize, c.minPacks))} {c.packName}</Text>}</Stack>; } },
            { accessor: 'supplier', title: t('po.supplier'), width: 230, render: (r, i) => <Select {...helpFirst(i, 'pur.proposal.first')} size="xs" value={sup(r)} searchable
              data={[...(r.catalogue ?? []).map((c) => ({ value: c.supplierId, label: `${c.isPreferred ? '★ ' : ''}${c.supplierName} · ${c.packName}${c.packPrice != null ? ` · ${fmtPrice(c.packPrice, c.currency)}` : ''}` })),
                ...(suppliers ?? []).filter((s) => !(r.catalogue ?? []).some((c) => c.supplierId === s.id)).map((s) => ({ value: s.id, label: s.name }))]}
              aria-label={`${t('po.supplier')} ${r.partNumber}`} placeholder={t('po.chooseSupplier')} onClick={(e) => e.stopPropagation()}
              onChange={(v) => setEdits((x) => ({ ...x, [key(r)]: { ...x[key(r)], supplierId: v } }))} /> },
            { accessor: 'value', title: t('po.estValue'), textAlign: 'right', noWrap: true, render: (r) => fmtPrice(value(r), currencyOf(r)) },
          ]}
        />
      </Card>
    </>
  );
}

export { PO_STATUSES };
