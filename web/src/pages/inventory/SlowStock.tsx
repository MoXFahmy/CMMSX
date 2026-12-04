import { useEffect, useState } from 'react';
import { Badge, Button, Card, Checkbox, Group, Loader, Modal, Pagination, Stack, Table, Text, Textarea } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconArrowsExchange, IconTrash } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { StockTxModal, type StockTxDefaults, type StockTxKind } from '@/components/StockTxModal';
import { fmtDate, fmtPrice, fmtQty, notifyError, notifySuccess } from '@/components/utils';
import { LIST_PAGE_SIZE, kindLabel, type SlowList, type SlowRow } from './stockLevels';

/** What Move and Write off open: the existing transfer or adjustment dialog (inventory.transact), prefilled from the row. */
export function txFor(row: SlowRow, action: 'move' | 'writeOff'): { kind: StockTxKind; defaults: StockTxDefaults } {
  const base = { partId: row.partId, part: { id: row.partId, partNumber: row.partNumber, name: row.partName }, storeId: row.storeId };
  return action === 'move'
    ? { kind: 'transfer', defaults: { ...base, toStoreId: row.usedIn[0]?.storeId ?? null, quantity: row.onHand } }
    : { kind: 'adjust', defaults: { ...base, quantity: row.onHand } };
}

/** The slow and obsolete levels, one line each (the phone scrolls sideways). Move and Write off show with inventory.transact. */
export function SlowTable({ rows, selected, onToggle, onToggleAll, canTransact, canManage, onMove, onWriteOff, currency }: {
  rows: SlowRow[]; selected: Set<string>; onToggle: (id: string) => void; onToggleAll: (all: boolean) => void; canTransact: boolean; canManage: boolean;
  onMove: (row: SlowRow) => void; onWriteOff: (row: SlowRow) => void; currency: string;
}) {
  const { t } = useTranslation();
  const all = rows.length > 0 && rows.every((r) => selected.has(r.id));
  return (
    <Card p={0} withBorder>
      <Table.ScrollContainer minWidth={1000}>
        <Table verticalSpacing="xs" fz="sm" highlightOnHover>
          <Table.Thead>
            <Table.Tr>
              <Table.Th w={36}>{canManage && <Checkbox aria-label={t('stock.selectAll')} checked={all} indeterminate={!all && rows.some((r) => selected.has(r.id))} disabled={rows.length === 0} onChange={(e) => onToggleAll(e.currentTarget.checked)} />}</Table.Th>
              <Table.Th>{t('stock.col.part')}</Table.Th>
              <Table.Th>{t('stock.col.store')}</Table.Th>
              <Table.Th>{t('stock.col.kind')}</Table.Th>
              <Table.Th ta="end">{t('stock.slow.onHand')}</Table.Th>
              <Table.Th ta="end">{t('stock.slow.value')}</Table.Th>
              <Table.Th>{t('stock.slow.lastUse')}</Table.Th>
              <Table.Th>{t('stock.slow.usedIn')}</Table.Th>
              {canTransact && <Table.Th w={180} />}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((r) => (
              <Table.Tr key={r.id} bg={selected.has(r.id) ? 'var(--mantine-primary-color-light)' : undefined}>
                <Table.Td>{canManage && <Checkbox aria-label={t('stock.select', { part: r.partNumber })} checked={selected.has(r.id)} onChange={() => onToggle(r.id)} />}</Table.Td>
                <Table.Td><Text fw={600} fz="sm">{r.partNumber}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{r.partName}</Text></Table.Td>
                <Table.Td><Text fz="sm">{r.storeName}</Text><Text fz="xs" c="dimmed">{r.siteName}</Text></Table.Td>
                <Table.Td><Badge variant="light" color="orange">{kindLabel(r.kind, t)}</Badge></Table.Td>
                <Table.Td ta="end">{fmtQty(r.onHand)}</Table.Td>
                <Table.Td ta="end">{fmtPrice(r.value, currency)}</Table.Td>
                <Table.Td>{r.lastUseOn ? fmtDate(r.lastUseOn) : <Text fz="sm" c="dimmed">{t('stock.slow.neverUsed')}</Text>}</Table.Td>
                <Table.Td>
                  {r.usedIn.length === 0 ? <Text fz="sm" c="dimmed">—</Text> : r.usedIn.map((u) => <Text key={u.storeId} fz="sm">{u.storeName} <Text span fz="xs" c="dimmed">{u.siteName}</Text></Text>)}
                </Table.Td>
                {canTransact && (
                  <Table.Td>
                    <Group gap={6} justify="flex-end" wrap="nowrap">
                      <Button size="xs" variant="default" leftSection={<IconArrowsExchange size={14} />} onClick={() => onMove(r)}>{t('stock.slow.move')}</Button>
                      <Button size="xs" variant="default" color="red" leftSection={<IconTrash size={14} />} onClick={() => onWriteOff(r)}>{t('stock.slow.writeOff')}</Button>
                    </Group>
                  </Table.Td>
                )}
              </Table.Tr>
            ))}
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={9}><Text c="dimmed" ta="center" py="md">{t('common.noRecords')}</Text></Table.Td></Table.Tr>}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

/** One page of the slow list from the server (100 lines), with the count and value at risk of the whole list. */
export const slowPage = (page: number) => get<SlowList>('/stock-optimisation/slow', { page, pageSize: LIST_PAGE_SIZE });

/** How many lines the whole list has and their value at risk, as the server counts them (not just this page). */
export function SlowSummary({ total, value, currency }: { total: number; value: number; currency: string }) {
  const { t } = useTranslation();
  return <Text fz="sm" fw={600}>{t('stock.slow.total', { count: total, value: fmtPrice(value, currency) })}</Text>;
}

/** The pager, once the list is longer than one page. */
export function SlowPager({ total, page, onPage }: { total: number; page: number; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / LIST_PAGE_SIZE));
  if (pages <= 1) return null;
  return <Group justify="center"><Pagination total={pages} value={Math.min(page, pages)} onChange={onPage} /></Group>;
}

/** Stock levels › Slow and obsolete: levels with little or no use and stock on hand, the value at risk, and where the part is used instead. */
export function SlowStock() {
  const { t } = useTranslation();
  const { me, can } = useAuth();
  const qc = useQueryClient();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const canManage = can(P.inventoryManage);
  const canTransact = can(P.inventoryTransact);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [proposing, setProposing] = useState(false);
  const [note, setNote] = useState('');
  const [tx, setTx] = useState<ReturnType<typeof txFor> | null>(null);
  const [page, setPage] = useState(1);
  const { data, isFetching } = useQuery({ queryKey: ['stock-levels', 'slow', page], queryFn: () => slowPage(page), placeholderData: (prev) => prev });
  // Ticks belong to the page on screen: another page starts with none, and a reload without a ticked row unticks it.
  useEffect(() => setSelected(new Set()), [page]);
  useEffect(() => { if (data) setSelected((s) => new Set([...s].filter((id) => data.rows.some((r) => r.id === id)))); }, [data]);
  const rows = data?.rows ?? [];

  const propose = useMutation({
    mutationFn: () => post<{ number: string }>('/stock-level-changes', { recommendationIds: [...selected], note: note.trim() || undefined }),
    onSuccess: async (r) => {
      notifySuccess(t('stock.proposed', { number: r.number })); setProposing(false); setNote(''); setSelected(new Set());
      await Promise.all([qc.invalidateQueries({ queryKey: ['stock-levels'] }), qc.invalidateQueries({ queryKey: ['stock-changes'] })]);
    },
    onError: notifyError,
  });

  return (
    <Stack>
      <Text c="dimmed" fz="sm" maw={760}>{t('stock.slow.hint')}</Text>
      <Group justify="space-between" wrap="wrap">
        <SlowSummary total={data?.total ?? 0} value={data?.value ?? 0} currency={currency} />
        {canManage && <Button disabled={selected.size === 0} onClick={() => setProposing(true)}>{t('stock.slow.propose', { count: selected.size })}</Button>}
      </Group>
      {isFetching && !data && <Group justify="center" py="xl"><Loader size="sm" /></Group>}
      {data && (
        <SlowTable rows={rows} selected={selected} currency={currency} canTransact={canTransact} canManage={canManage}
          onToggle={(id) => setSelected((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; })}
          onToggleAll={(all) => setSelected(all ? new Set(rows.map((r) => r.id)) : new Set())}
          onMove={(r) => setTx(txFor(r, 'move'))} onWriteOff={(r) => setTx(txFor(r, 'writeOff'))} />
      )}
      {data && <SlowPager total={data.total} page={page} onPage={setPage} />}
      {tx && (
        <StockTxModal key={`${tx.kind}-${tx.defaults.partId}-${tx.defaults.storeId}`} kind={tx.kind} opened defaults={tx.defaults} onClose={() => setTx(null)}
          onDone={() => qc.invalidateQueries({ queryKey: ['stock-levels'] })} />
      )}
      <Modal opened={proposing} onClose={() => setProposing(false)} title={t('stock.proposeTitle')}>
        <Stack>
          <Text fz="sm">{t('stock.slow.proposeText', { count: selected.size })}</Text>
          <Textarea label={t('stock.note')} value={note} maxLength={500} autosize minRows={2} onChange={(e) => setNote(e.currentTarget.value)} />
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setProposing(false)}>{t('common.cancel')}</Button>
            <Button loading={propose.isPending} onClick={() => propose.mutate()}>{t('stock.propose')}</Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  );
}
