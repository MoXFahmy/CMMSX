import { useState } from 'react';
import { Button, Card, Drawer, Group, Modal, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconPlus, IconShoppingCartPlus } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmAction } from '@/components/confirm';
import { draftsFromShortages } from '@/pages/purchasing/purchaseRequests';
import { fmtDate, fmtDateTime, fmtQty, notifyError, notifySuccess, notifyWarning } from '@/components/utils';
import { StatusChip } from '@/components/StatusChip';
import { helpFirst } from '@/help/shell/anchor';
import { type Tone } from '@/components/tones';

type Store = { id: string; code: string; name: string; siteId: string };
type KitNeed = { componentPartId: string; partNumber: string; partName: string; unitOfMeasure: string; needed: number; available: number; short: number };
type Shortage = { workOrderId: string; workOrderNumber: string; dueDate?: string | null; partId: string; partNumber: string; partName: string; unitOfMeasure: string; storeId: string; storeCode: string; short: number;
  /** 0.34.0: a short kit is assembled, not bought: its parts are listed; onItsWay is what shipments to the store still carry. */
  isKit?: boolean; kitParts?: KitNeed[] | null; onItsWay?: number };
/** A row of the table: a short line, or one part of a short kit under it. */
type ShortLine = { key: string; line: Shortage; part?: KitNeed };
type CountRow = { id: string; name: string; storeId: string; storeCode: string; status: 'Open' | 'Posted' | 'Cancelled'; lines: number; createdAt: string; postedAt?: string | null };
type CountDetail = {
  id: string; name: string; status: CountRow['status']; store: { id: string; code: string; name: string };
  lines: { partId: string; partNumber: string; partName: string; unitOfMeasure: string; bin?: string | null; expected: number; counted: number; movedSince: number; difference: number; countedByName?: string | null; countedAt: string }[];
};

const useStores = () => useQuery({ queryKey: ['stores'], queryFn: () => get<Store[]>('/stores') });

/** Inventory › Short for work (0.11.0): planned parts on open work that their store can't cover — the store keeper's list. */
/** A stock count's state as a status tone: open, posted (done), anything else neutral. */
const countTone = (s: string): Tone => (s === 'Open' ? 'open' : s === 'Posted' ? 'done' : 'neutral');

export function ShortagesTab() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const [store, setStore] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const { data: stores } = useStores();
  const { data, isFetching } = useQuery({ queryKey: ['shortages', store], queryFn: () => get<Shortage[]>('/inventory/shortages', { storeId: store ?? undefined }) });
  const mayRequest = can(P.purchasingRequest);
  const lines: ShortLine[] = (data ?? []).flatMap((r) => [{ key: `${r.workOrderId}-${r.partId}-${r.storeId}`, line: r },
    ...(r.isKit ? (r.kitParts ?? []).filter((k) => k.short > 0).map((k) => ({ key: `${r.workOrderId}-${r.partId}-${r.storeId}-${k.componentPartId}`, line: r, part: k })) : [])]);
  const [selected, setSelected] = useState<ShortLine[]>([]);
  // 0.16.0: what's short becomes draft purchase requests, one per site, each line for its work order.
  const request = async () => {
    setBusy(true);
    try {
      const siteOf = new Map((stores ?? []).map((s) => [s.id, s.siteId]));
      const rowOf = (x: ShortLine) => x.part
        ? { partId: x.part.componentPartId, storeId: x.line.storeId, siteId: siteOf.get(x.line.storeId) ?? '', short: x.part.short, workOrderId: x.line.workOrderId, dueDate: x.line.dueDate ?? null,
          description: x.part.partName, unitOfMeasure: x.part.unitOfMeasure, kit: { number: x.line.partNumber, workOrderNumber: x.line.workOrderNumber } }
        : { partId: x.line.partId, storeId: x.line.storeId, siteId: siteOf.get(x.line.storeId) ?? '', short: x.line.short, workOrderId: x.line.workOrderId, dueDate: x.line.dueDate ?? null,
          description: x.line.partName, unitOfMeasure: x.line.unitOfMeasure, isKit: x.line.isKit };
      const { drafts, skipped } = draftsFromShortages(selected.map(rowOf), (kit, wo) => t('pr.forKit', { kit, wo }));
      // Lines it can't use are named, with why; the others carry on as before (0.29.1).
      const unused = skipped.map((x) => {
        const found = selected.find((r) => { const o = rowOf(r); return o.partId === x.row.partId && o.storeId === x.row.storeId && o.workOrderId === x.row.workOrderId; });
        return t('pr.shortSkippedLine', { work: found?.line.workOrderNumber ?? '', part: `${found?.part?.partNumber ?? found?.line.partNumber ?? ''} · ${found?.part?.partName ?? found?.line.partName ?? x.row.description}`, store: found?.line.storeCode ?? '' });
      });
      if (unused.length) notifyWarning(`${t('pr.shortSkipped')} ${unused.join('; ')}`);
      const made: { id: string; number: string }[] = [];
      for (const d of drafts) made.push(await post<{ id: string; number: string }>('/purchase-requests', { siteId: d.siteId, lines: d.lines }));
      if (made.length) notifySuccess(t('pr.requestsCreated', { count: made.length, numbers: made.map((m) => m.number).join(', ') }));
      setSelected(unused.length ? selected.filter((r) => { const o = rowOf(r); return skipped.some((x) => x.row.partId === o.partId && x.row.storeId === o.storeId && x.row.workOrderId === o.workOrderId); }) : []);
      await qc.invalidateQueries({ queryKey: ['purchase-requests'] });
      if (made.length === 1 && !unused.length) navigate(`/purchasing/requests/${made[0].id}`);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Stack data-help="inv.shortages.list">
      <Group justify="space-between">
        <Text c="dimmed" fz="sm">{t('invPhone.shortagesHint')}</Text>
        <Group gap="xs">
          {mayRequest && <Button leftSection={<IconShoppingCartPlus size={16} />} disabled={!selected.length} loading={busy} onClick={request}>{t('pr.requestSelected', { count: selected.length })}</Button>}
          <Select placeholder={t('invPhone.allStores')} clearable w={220} data={(stores ?? []).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={store} onChange={setStore} />
        </Group>
      </Group>
      <DataTable withTableBorder borderRadius="sm" minHeight={140} fetching={isFetching} records={lines} idAccessor="key"
        selectedRecords={mayRequest ? selected : undefined} onSelectedRecordsChange={mayRequest ? setSelected : undefined} isRecordSelectable={(r) => !r.line.isKit || !!r.part}
        noRecordsText={t('invPhone.noShortages')}
        columns={[
          { accessor: 'workOrderNumber', title: t('wo.number'), render: (r, i) => (r.part ? null : <Link {...helpFirst(i, 'inv.shortages.first')} to={`/work-orders/${r.line.workOrderId}`}>{r.line.workOrderNumber}</Link>) },
          { accessor: 'dueDate', title: t('wo.due'), render: (r) => (r.part ? null : fmtDate(r.line.dueDate)) },
          { accessor: 'partNumber', title: t('inv.part'), render: (r) => r.part
            ? <Text fz="sm" ps="md">{r.part.partNumber} · {r.part.partName}</Text>
            : <Group gap={6}><Link to={`/inventory/parts/${r.line.partId}`}>{r.line.partNumber} · {r.line.partName}</Link>{r.line.isKit && <StatusChip tone="neutral" label={t('kits.isKit')} />}</Group> },
          { accessor: 'storeCode', title: t('invPhone.store'), render: (r) => (r.part ? null : r.line.storeCode) },
          { accessor: 'short', title: t('invPhone.short'), textAlign: 'right', render: (r) => (
            <Group gap={6} justify="flex-end">
              {!r.part && !!r.line.onItsWay && r.line.onItsWay > 0 && <StatusChip tone="open" label={t('invPhone.onItsWay', { qty: `${fmtQty(r.line.onItsWay)} ${r.line.unitOfMeasure}` })} />}
              <StatusChip tone="warning" label={r.part ? `${fmtQty(r.part.short)} ${r.part.unitOfMeasure}` : `${fmtQty(r.line.short)} ${r.line.unitOfMeasure}`} />
            </Group>) },
          { accessor: 'actions', title: '', render: (r) => (r.line.isKit && !r.part
            ? <Button size="compact-xs" variant="light" component={Link} to={`/inventory/parts/${r.line.partId}?tab=kit`}>{t('kits.assemble')}</Button> : null) },
        ]} />
    </Stack>
  );
}

/** Inventory › Stock counts (0.11.0): open a count, people count on the phone, review the differences and post. */
export function StockCountsTab() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const { data: stores } = useStores();
  const { data, isFetching } = useQuery({ queryKey: ['stock-counts'], queryFn: () => get<CountRow[]>('/stock-counts') });
  const [creating, setCreating] = useState(false);
  const [store, setStore] = useState<string | null>(null);
  const [name, setName] = useState('');
  const [open, setOpen] = useState<string | null>(null);
  const create = async () => {
    try { await post('/stock-counts', { storeId: store, name: name.trim() || null }); notifySuccess(t('common.saved')); setCreating(false); setName(''); await qc.invalidateQueries({ queryKey: ['stock-counts'] }); }
    catch (e) { notifyError(e); }
  };
  return (
    <Stack>
      <Group justify="space-between">
        <Text c="dimmed" fz="sm">{t('invPhone.countsHint')}</Text>
        {can(P.inventoryTransact) && <Button data-help="inv.counts.new" leftSection={<IconPlus size={16} />} onClick={() => setCreating(true)}>{t('invPhone.newCount')}</Button>}
      </Group>
      <DataTable withTableBorder borderRadius="sm" minHeight={140} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')} onRowClick={({ record }) => setOpen(record.id)}
        columns={[
          { accessor: 'name', title: t('common.name'), render: (r, i) => <span {...helpFirst(i, 'inv.counts.first')}>{r.name}</span> },
          { accessor: 'storeCode', title: t('invPhone.store') },
          { accessor: 'lines', title: t('invPhone.partsCounted'), textAlign: 'right' },
          { accessor: 'status', title: t('common.status'), render: (r) => <StatusChip tone={countTone(r.status)} label={t(`invPhone.status.${r.status}`)} /> },
          { accessor: 'createdAt', title: t('invPhone.opened'), render: (r) => fmtDateTime(r.createdAt) },
        ]} />
      <Modal opened={creating} onClose={() => setCreating(false)} title={t('invPhone.newCount')}>
        <Stack>
          <Select data-help="inv.counts.store" label={t('invPhone.store')} required data={(stores ?? []).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={store} onChange={setStore} />
          <TextInput data-help="inv.counts.name" label={t('common.name')} placeholder={t('invPhone.countNameHint')} value={name} onChange={(e) => setName(e.currentTarget.value)} />
          <Button data-help="inv.counts.open" disabled={!store} onClick={create}>{t('invPhone.openCount')}</Button>
        </Stack>
      </Modal>
      <CountDrawer id={open} onClose={() => setOpen(null)} />
    </Stack>
  );
}

export function CountDrawer({ id, onClose }: { id: string | null; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const { data: c } = useQuery({ queryKey: ['stock-count', id], queryFn: () => get<CountDetail>(`/stock-counts/${id}`), enabled: !!id });
  const refresh = async () => { await qc.invalidateQueries({ queryKey: ['stock-count', id] }); await qc.invalidateQueries({ queryKey: ['stock-counts'] }); };
  const act = (path: 'post' | 'cancel') => confirmAction(t(path === 'post' ? 'invPhone.postConfirm' : 'invPhone.cancelConfirm'), async () => {
    try {
      const r = await post<{ adjusted?: number; skipped?: string[] }>(`/stock-counts/${id}/${path}`);
      notifySuccess(path === 'post' ? t('invPhone.posted', { count: r?.adjusted ?? 0 }) : t('common.saved'));
      // A cycle count skips parts that became inactive, serial or shelf-life since it started: name them.
      if (path === 'post' && r?.skipped?.length) notifyWarning(t('invPhone.skippedParts', { parts: r.skipped.join(', ') }));
      await refresh();
    }
    catch (e) { notifyError(e); }
  });
  const changed = (c?.lines ?? []).filter((l) => l.difference !== 0).length;
  return (
    <Drawer opened={!!id} onClose={onClose} position="right" size="xl" title={c ? `${c.name} · ${c.store.code}` : ''}>
      {c && (
        <Stack>
          <Group justify="space-between">
            <StatusChip tone={countTone(c.status)} label={t(`invPhone.status.${c.status}`)} />
            {c.status === 'Open' && can(P.inventoryTransact) && (
              <Group gap="xs">
                <Button variant="default" color="red" onClick={() => act('cancel')}>{t('invPhone.cancelCount')}</Button>
                <Button data-help="inv.counts.post" disabled={c.lines.length === 0} onClick={() => act('post')}>{t('invPhone.post', { count: changed })}</Button>
              </Group>
            )}
          </Group>
          <Card p={0}>
            <Table striped verticalSpacing={6}>
              <Table.Thead><Table.Tr>
                <Table.Th>{t('inv.part')}</Table.Th><Table.Th>{t('invPhone.bin')}</Table.Th><Table.Th ta="end">{t('invPhone.expected')}</Table.Th>
                <Table.Th ta="end">{t('invPhone.counted')}</Table.Th><Table.Th ta="end">{t('invPhone.difference')}</Table.Th><Table.Th>{t('invPhone.countedBy')}</Table.Th>
              </Table.Tr></Table.Thead>
              <Table.Tbody>
                {c.lines.length === 0 && <Table.Tr><Table.Td colSpan={6}><Text c="dimmed" ta="center" py="md">{t('invPhone.nothingCounted')}</Text></Table.Td></Table.Tr>}
                {c.lines.map((l) => (
                  <Table.Tr key={l.partId}>
                    <Table.Td><Text fz="sm">{l.partNumber} · {l.partName}</Text></Table.Td><Table.Td>{l.bin ?? '—'}</Table.Td>
                    <Table.Td ta="end">{fmtQty(l.expected)}</Table.Td><Table.Td ta="end">{fmtQty(l.counted)}{l.movedSince !== 0 && <Text fz="xs" c="dimmed">{t('invPhone.movedSince', { qty: `${l.movedSince > 0 ? '+' : ''}${fmtQty(l.movedSince)}` })}</Text>}</Table.Td>
                    <Table.Td ta="end"><Text fz="sm" c={l.difference < 0 ? 'red' : l.difference > 0 ? 'teal' : undefined}>{l.difference > 0 ? '+' : ''}{fmtQty(l.difference)}</Text></Table.Td>
                    <Table.Td><Text fz="xs" c="dimmed">{l.countedByName} · {fmtDateTime(l.countedAt)}</Text></Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Card>
        </Stack>
      )}
    </Drawer>
  );
}
