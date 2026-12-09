import { useEffect, useState } from 'react';
import { Badge, Button, Card, Checkbox, Group, NumberInput, SegmentedControl, Select, Stack, Table, Text } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconPrinter } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { fmtDate, fmtQty, notifyError, notifySuccess, notifyWarning, toIsoDate } from '@/components/utils';
import { byJob, defaultStage, jobsToMark, type PickList, type PickRow, type ReadyResult } from './pickList';
import { helpFirst } from '@/help/shell/anchor';

type Store = { id: string; code: string; name: string };

type ViewProps = {
  list: PickList; byJob: boolean; quantities: Record<string, number | ''>; busy: boolean;
  onQuantity: (lineId: string, value: number | '') => void; onStage: (row: PickRow, quantity: number) => void; onUnstage: (row: PickRow) => void;
  onReady: (workOrderId: string) => void; onReadyAll: () => void; onPutBack: (lineId: string) => void;
};

/** One table of pick lines: tick to stage, with the quantity to set aside. */
function Lines({ rows, showJob, p, tableIndex }: { rows: PickRow[]; showJob: boolean; p: ViewProps; tableIndex: number }) {
  const { t } = useTranslation();
  return (
    <Table {...helpFirst(tableIndex, 'inv.pick.first')} verticalSpacing={4} withTableBorder>
      <Table.Thead><Table.Tr>
        <Table.Th w={40}>{t('inv.pick.staged')}</Table.Th>
        <Table.Th>{t('inv.bin')}</Table.Th>
        <Table.Th>{t('inv.part')}</Table.Th>
        {showJob && <Table.Th>{t('wo.number')}</Table.Th>}
        <Table.Th ta="end">{t('inv.pick.toIssue')}</Table.Th>
        <Table.Th ta="end">{t('inv.pick.available')}</Table.Th>
        <Table.Th>{t('inv.pick.neededOn')}</Table.Th>
        <Table.Th>{t('inv.pick.requestedBy')}</Table.Th>
        <Table.Th w={130}>{t('inv.pick.quantity')}</Table.Th>
      </Table.Tr></Table.Thead>
      <Table.Tbody>
        {rows.map((r, ri) => {
          const qty = p.quantities[r.lineId] ?? defaultStage(r);
          return (
            <Table.Tr key={r.lineId}>
              <Table.Td>
                <Checkbox {...helpFirst(tableIndex === 0 ? ri : 1, 'inv.pick.stage')} aria-label={t('inv.pick.stage')} checked={r.staged > 0} disabled={p.busy || (r.staged <= 0 && !(Number(qty) > 0))}
                  onChange={(e) => (e.currentTarget.checked ? p.onStage(r, Number(qty)) : p.onUnstage(r))} />
              </Table.Td>
              <Table.Td>{r.bin ?? '—'}</Table.Td>
              <Table.Td>
                <Text fz="sm">{r.partNumber} · {r.partName}{r.isKit && <Badge ms={6} size="xs" variant="light">{t('kits.isKit')}</Badge>}</Text>
              </Table.Td>
              {showJob && <Table.Td><Text fz="sm">{r.workOrderNumber}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{r.title}</Text></Table.Td>}
              <Table.Td ta="end">{fmtQty(r.stillToIssue)} {r.unit}</Table.Td>
              <Table.Td ta="end">
                {r.short > 0 ? <Badge color="orange" variant="light">{t('inv.pick.short', { count: r.short })}</Badge> : <>{fmtQty(r.available)} {r.unit}</>}
              </Table.Td>
              <Table.Td>{r.neededOn ? fmtDate(r.neededOn) : '—'}{r.late && <Badge ms={6} size="xs" color="red" variant="light">{t('inv.pick.late')}</Badge>}</Table.Td>
              <Table.Td>{r.requests.length ? r.requests.map((q) => `${q.requestedBy} (${fmtQty(q.quantity)})`).join(', ') : '—'}</Table.Td>
              <Table.Td>
                <NumberInput size="xs" min={0} max={r.stillToIssue} decimalScale={3} hideControls value={qty} disabled={p.busy} aria-label={t('inv.pick.quantity')}
                  onChange={(v) => p.onQuantity(r.lineId, v === '' ? '' : Number(v))}
                  onBlur={() => { if (r.staged > 0 && Number(qty) > 0 && Number(qty) !== r.staged) p.onStage(r, Number(qty)); }} />
              </Table.Td>
            </Table.Tr>
          );
        })}
      </Table.Tbody>
    </Table>
  );
}

/** The list itself (no data loading), so it can be shown and tested on its own. */
export function PickListView(p: ViewProps) {
  const { t } = useTranslation();
  const { list } = p;
  const toMark = jobsToMark(list.rows);
  return (
    <Stack className="pick-list">
      <Group justify="space-between" className="no-print">
        <Text c="dimmed" fz="sm">{list.stagingBin ? t('inv.pick.stagingBin', { bin: list.stagingBin }) : t('inv.pick.noStagingBin')}</Text>
        <Button {...helpFirst(0, 'inv.pick.ready-all')} variant="default" disabled={!toMark.length || p.busy} onClick={p.onReadyAll}>{t('inv.pick.readyAll')}</Button>
      </Group>
      {!list.rows.length && <Text c="dimmed" ta="center" py="md">{t('inv.pick.nothing')}</Text>}
      {p.byJob
        ? byJob(list.rows).map((g, gi) => {
          const first = g.rows[0];
          const marked = !!first.partsReadyAt;
          return (
            <Card key={g.workOrderNumber} withBorder p="sm">
              <Group justify="space-between" mb="xs">
                <Group gap="xs"><Text fw={600}>{g.workOrderNumber}</Text><Text c="dimmed" fz="sm">{first.title}</Text>
                  {marked && <Badge color="teal" variant="light">{t('wo.partsReady')}</Badge>}</Group>
                <Button size="xs" variant="light" className="no-print" disabled={p.busy || !g.rows.some((r) => r.staged > 0)} onClick={() => p.onReady(first.workOrderId)}>{t('inv.pick.markReady')}</Button>
              </Group>
              <Lines rows={g.rows} showJob={false} p={p} tableIndex={gi} />
            </Card>
          );
        })
        : list.rows.length > 0 && <Lines rows={list.rows} showJob p={p} tableIndex={0} />}
      {list.putBack.length > 0 && (
        <Card withBorder p="sm">
          <Text fw={600} mb={4}>{t('inv.pick.putBack')}</Text>
          <Text c="dimmed" fz="xs" mb="xs">{t('inv.pick.putBackHint')}</Text>
          <Table verticalSpacing={4}>
            <Table.Thead><Table.Tr>
              <Table.Th>{t('inv.part')}</Table.Th><Table.Th>{t('wo.number')}</Table.Th><Table.Th>{t('inv.pick.from')}</Table.Th><Table.Th>{t('inv.bin')}</Table.Th>
              <Table.Th ta="end">{t('inv.pick.quantity')}</Table.Th><Table.Th>{t('inv.pick.why')}</Table.Th><Table.Th className="no-print" />
            </Table.Tr></Table.Thead>
            <Table.Tbody>
              {list.putBack.map((r) => (
                <Table.Tr key={r.lineId}>
                  <Table.Td>{r.partNumber} · {r.partName}</Table.Td><Table.Td>{r.workOrderNumber}</Table.Td><Table.Td>{r.stagingBin ?? '—'}</Table.Td><Table.Td>{r.bin ?? '—'}</Table.Td>
                  <Table.Td ta="end">{fmtQty(r.quantity)} {r.unitOfMeasure}</Table.Td>
                  <Table.Td>{r.reason === 'closed' ? t('inv.pick.reasonClosed') : t('inv.pick.reasonCut')}</Table.Td>
                  <Table.Td className="no-print"><Button size="xs" variant="light" disabled={p.busy} onClick={() => p.onPutBack(r.lineId)}>{t('inv.pick.putBackDone')}</Button></Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Card>
      )}
    </Stack>
  );
}

/** Inventory › Pick lists (0.34.0): what the store sets aside for the jobs due, in shelf order or by job, and telling the technicians it is ready. */
export function PickListsTab() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [params, setParams] = useSearchParams();
  const workOrderId = params.get('workOrder');
  const [store, setStore] = useState<string | null>(params.get('store'));
  const [day, setDay] = useState<string | null>(null); // Mantine 8 hands back 'YYYY-MM-DD': kept as picked, never through a UTC Date
  const [grouped, setGrouped] = useState(false);
  const [quantities, setQuantities] = useState<Record<string, number | ''>>({});
  const [busy, setBusy] = useState(false);
  const { data: stores } = useQuery({ queryKey: ['stores'], queryFn: () => get<Store[]>('/stores') });
  useEffect(() => { if (!store && stores?.length) setStore(stores[0].id); }, [store, stores]);
  const dayText = toIsoDate(day);
  const { data, isFetching } = useQuery({
    queryKey: ['pick-list', store, dayText, workOrderId], enabled: !!store,
    queryFn: () => get<PickList>('/inventory/pick-list', { storeId: store ?? undefined, day: dayText ?? undefined, workOrderId: workOrderId ?? undefined }),
  });
  const refresh = async () => { await qc.invalidateQueries({ queryKey: ['pick-list'] }); };
  const run = async (work: () => Promise<void>) => { setBusy(true); try { await work(); await refresh(); } catch (e) { notifyError(e); await refresh(); } finally { setBusy(false); } };
  const stage = (row: PickRow, quantity: number) => run(async () => { await post('/inventory/pick-list/stage', { lineId: row.lineId, quantity }); setQuantities((q) => { const { [row.lineId]: _, ...rest } = q; return rest; }); });
  const unstage = (row: PickRow) => run(async () => { await post('/inventory/pick-list/unstage', { lineId: row.lineId }); });
  const putBack = (lineId: string) => run(async () => { await post('/inventory/pick-list/put-back', { lineId }); });
  const ready = (ids: string[]) => run(async () => {
    const done: ReadyResult[] = [];
    for (const id of ids) done.push(...await post<ReadyResult[]>('/inventory/pick-list/ready', { storeId: store, workOrderIds: [id] }));
    if (done.length) notifySuccess(t('inv.pick.readySummary', { count: done.length })); else notifyWarning(t('inv.pick.readyNone'));
  });
  return (
    <Stack>
      <Group justify="space-between" className="no-print" align="flex-end">
        <Group align="flex-end">
          <Select data-help="inv.pick.store" label={t('invPhone.store')} w={220} allowDeselect={false} data={(stores ?? []).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={store} onChange={setStore} />
          {!workOrderId && <DateInput data-help="inv.pick.day" label={t('inv.pick.day')} placeholder={t('inv.pick.today')} clearable valueFormat="DD MMM YYYY" value={day} onChange={setDay} />}
          <SegmentedControl value={grouped ? 'job' : 'bin'} onChange={(v) => setGrouped(v === 'job')}
            data={[{ value: 'bin', label: t('inv.pick.binOrder') }, { value: 'job', label: t('inv.pick.byJob') }]} />
        </Group>
        <Button data-help="inv.pick.print" variant="default" leftSection={<IconPrinter size={16} />} onClick={() => window.print()}>{t('inv.pick.print')}</Button>
      </Group>
      {workOrderId && (
        <Group gap="xs" className="no-print"><Text fz="sm">{t('inv.pick.oneJob')}</Text>
          <Button size="compact-xs" variant="subtle" onClick={() => { const next = new URLSearchParams(params); next.delete('workOrder'); setParams(next); }}>{t('inv.pick.showDay')}</Button></Group>
      )}
      {data && <Text fw={600} className="print-only">{data.storeCode} · {data.storeName} · {fmtDate(data.day)}</Text>}
      {!data && !isFetching && <Text c="dimmed" ta="center" py="xl">{t('common.noRecords')}</Text>}
      {data && <PickListView list={data} byJob={grouped} quantities={quantities} busy={busy || isFetching}
        onQuantity={(id, v) => setQuantities((q) => ({ ...q, [id]: v }))} onStage={stage} onUnstage={unstage} onPutBack={putBack}
        onReady={(id) => ready([id])} onReadyAll={() => ready(jobsToMark(data.rows))} />}
    </Stack>
  );
}
