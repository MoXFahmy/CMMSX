import { useEffect, useState } from 'react';
import { DateInput } from '@mantine/dates';
import { ActionIcon, Alert, Badge, Button, Group, List, Modal, NumberInput, Select, SimpleGrid, Stack, Table, Text, TextInput, Textarea } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconTrash } from '@tabler/icons-react';
import { ApiError, get, post } from '@/api/client';
import { PartPicker, useStores } from '@/components/PartPicker';
import { helpFirst } from '@/help/shell/anchor';
import { fmtDate, fmtPrice, fmtQty, notifyError, notifySuccess, toIsoDate } from '@/components/utils';
import { receiveBody, shipmentActions, type DestinationStore, type ShipmentActions, type ShipmentDetail, type ShipmentEnd, type ShipmentStatus } from './transferMode';

export const STATUS_COLOR: Record<ShipmentStatus, string> = { InTransit: 'blue', PartlyReceived: 'orange', Received: 'teal', Returned: 'gray', Closed: 'gray' };

/** The stores a shipment can go to: every active store of the organization (a keeper sees only code, name and site). */
export function useDestinations(enabled = true) {
  return useQuery({ queryKey: ['store-destinations'], queryFn: () => get<DestinationStore[]>('/inventory/stores/destinations'), staleTime: 60_000, enabled });
}

/** What a shipment changes: the lists and the stock around it. */
export async function refreshStock(qc: ReturnType<typeof useQueryClient>) {
  await Promise.all(['shipments', 'shipment', 'part', 'parts', 'stock-tx', 'stores', 'part-lookup'].map((k) => qc.invalidateQueries({ queryKey: [k] })));
}

const endLabel = (e: ShipmentEnd | null) => (e ? `${e.code} · ${e.name}` : '—');

type ReservedRows = { title: string; reserved: { workOrderId: string; workOrderNumber: string; title?: string; moreShort: number; partNumber: string }[] };

/** The "Ship anyway?" answer: the jobs the shipment would leave short, asked per part. */
export function ReservedAlert({ reserved }: { reserved: ReservedRows }) {
  const { t } = useTranslation();
  return (
    <Alert color="orange" title={t('plan.reservedTitle')}>
      <Text fz="sm">{t('plan.reservedBody')}</Text>
      <List size="sm" mt={4}>
        {reserved.reserved.map((r) => <List.Item key={`${r.workOrderId}-${r.partNumber}`}>{r.workOrderNumber}{r.title ? ` · ${r.title}` : ''} — {r.partNumber}: {t('kits.moreShort', { qty: fmtQty(r.moreShort) })}</List.Item>)}
      </List>
    </Alert>
  );
}

type Row = { key: number; partId: string | null; part: { id: string; partNumber: string; name: string } | null; quantity: number | ''; batchNumber: string };

/** A new shipment: the store it leaves, the store it goes to, and the parts with their quantities. */
export function NewShipmentDialog({ onClose, defaultFromStoreId }: { onClose: () => void; defaultFromStoreId?: string | null }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: stores } = useStores();
  const { data: destinations } = useDestinations();
  const active = (stores ?? []).filter((s) => s.isActive);
  const [from, setFrom] = useState<string | null>(defaultFromStoreId ?? (active.length === 1 ? active[0].id : null));
  const [to, setTo] = useState<string | null>(null);
  const [date, setDate] = useState<Date | string | null>(new Date());
  const [note, setNote] = useState('');
  const [rows, setRows] = useState<Row[]>([{ key: 0, partId: null, part: null, quantity: 1, batchNumber: '' }]);
  const [next, setNext] = useState(1);
  const [reserved, setReserved] = useState<ReservedRows | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { setReserved(null); }, [from, to, rows]);
  const change = (key: number, patch: Partial<Row>) => setRows((rs) => rs.map((r) => (r.key === key ? { ...r, ...patch } : r)));
  const filled = rows.filter((r) => r.partId && r.quantity !== '' && Number(r.quantity) > 0);
  const send = async () => {
    if (!from || !to) return;
    setBusy(true); setError(null);
    try {
      await post('/inventory/shipments', { fromStoreId: from, toStoreId: to, date: toIsoDate(date), note: note || null,
        lines: filled.map((r) => ({ partId: r.partId, quantity: Number(r.quantity), batchNumber: r.batchNumber || null })), confirm: reserved !== null });
      notifySuccess(t('inv.ship.shipped'));
      await refreshStock(qc);
      onClose();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409 && Array.isArray((e.body as ReservedRows | undefined)?.reserved)) setReserved(e.body as ReservedRows);
      else if (e instanceof ApiError) setError(e.message); else notifyError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={t('inv.ship.new')} size="lg">
      <Stack>
        <Text fz="sm" c="dimmed">{t('inv.ship.newHint')}</Text>
        <SimpleGrid cols={{ base: 1, sm: 2 }}>
          <Select data-help="inv.ship.from" label={t('inv.fromStore')} required searchable data={active.map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={from} onChange={setFrom} />
          <Select data-help="inv.ship.to" label={t('inv.toStore')} required searchable value={to} onChange={setTo}
            data={(destinations ?? []).filter((d) => d.id !== from).map((d) => ({ value: d.id, label: `${d.code} · ${d.name} (${d.siteName})` }))} />
        </SimpleGrid>
        <DateInput label={t('inv.date')} required maxDate={new Date()} valueFormat="DD MMM YYYY" value={date} onChange={setDate} />
        {rows.map((r, ri) => (
          <Group key={r.key} align="flex-end" wrap="nowrap">
            <div style={{ flex: 1 }}>
              <PartPicker helpProps={helpFirst(ri, 'inv.ship.part')} value={r.partId} label={t('inv.part')} storeId={from} initial={r.part}
                onChange={(id, part) => change(r.key, { partId: id, part: part ? { id: part.id, partNumber: part.partNumber, name: part.name } : null })} />
            </div>
            <NumberInput {...helpFirst(ri, 'inv.ship.qty')} label={t('inv.quantity')} w={110} min={0} decimalScale={3} value={r.quantity} onChange={(v) => change(r.key, { quantity: v === '' ? '' : Number(v) })} />
            <TextInput label={t('inv.batch')} w={120} value={r.batchNumber} onChange={(e) => change(r.key, { batchNumber: e.currentTarget.value })} />
            <ActionIcon variant="subtle" color="red" mb={4} aria-label={t('common.delete')} onClick={() => setRows((rs) => rs.filter((x) => x.key !== r.key))}><IconTrash size={16} /></ActionIcon>
          </Group>
        ))}
        <Group><Button size="xs" variant="default" leftSection={<IconPlus size={14} />} onClick={() => { setRows((rs) => [...rs, { key: next, partId: null, part: null, quantity: 1, batchNumber: '' }]); setNext(next + 1); }}>{t('kits.addPart')}</Button></Group>
        <TextInput label={t('common.notes')} value={note} onChange={(e) => setNote(e.currentTarget.value)} />
        {reserved && <ReservedAlert reserved={reserved} />}
        {error && <Alert color="red" p="xs">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button data-help="inv.ship.send" loading={busy} disabled={!from || !to || filled.length === 0} color={reserved ? 'orange' : undefined} onClick={send}>{reserved ? t('inv.ship.shipAnyway') : t('inv.ship.ship')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/** A shipment as it reads: both ends, its lines, and the buttons the person has on it. */
export function ShipmentView({ shipment, currency, actions, onReceive, onSendBack, onCloseShort }: {
  shipment: ShipmentDetail; currency: string; actions: ShipmentActions; onReceive: () => void; onSendBack: () => void; onCloseShort: () => void;
}) {
  const { t } = useTranslation();
  return (
    <Stack>
      <Group justify="space-between" wrap="wrap">
        <div>
          <Group gap="xs"><Text fw={600}>{shipment.number}</Text><Badge variant="light" color={STATUS_COLOR[shipment.status]}>{t(`inv.ship.status.${shipment.status}`)}</Badge></Group>
          <Text fz="sm" c="dimmed">{endLabel(shipment.from)} ({shipment.from?.siteName ?? '—'}) → {endLabel(shipment.to)} ({shipment.to?.siteName ?? '—'})</Text>
          <Text fz="sm" c="dimmed">{fmtDate(shipment.shippedOn)}{shipment.shippedByName ? ` · ${shipment.shippedByName}` : ''}{shipment.note ? ` · ${shipment.note}` : ''}</Text>
        </div>
        <Text fz="sm">{t('inv.ship.valueInTransit')}: <b>{fmtPrice(shipment.valueInTransit, currency)}</b></Text>
      </Group>
      <Table.ScrollContainer minWidth={560}>
        <Table verticalSpacing="xs">
          <Table.Thead><Table.Tr>
            <Table.Th>{t('inv.part')}</Table.Th><Table.Th ta="end">{t('inv.ship.sent')}</Table.Th><Table.Th ta="end">{t('inv.ship.received')}</Table.Th>
            <Table.Th ta="end">{t('inv.ship.sentBack')}</Table.Th><Table.Th ta="end">{t('inv.ship.lost')}</Table.Th><Table.Th ta="end">{t('inv.ship.inTransit')}</Table.Th><Table.Th ta="end">{t('inv.unitCost')}</Table.Th>
          </Table.Tr></Table.Thead>
          <Table.Tbody>
            {shipment.lines.map((l) => (
              <Table.Tr key={l.id}>
                <Table.Td><Text fz="sm" fw={600}>{l.partNumber}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{l.partName}{l.batchNumber ? ` · ${t('inv.batch')} ${l.batchNumber}` : ''}</Text></Table.Td>
                <Table.Td ta="end">{fmtQty(l.quantity)} {l.unit}</Table.Td><Table.Td ta="end">{fmtQty(l.received)}</Table.Td>
                <Table.Td ta="end">{fmtQty(l.sentBack)}</Table.Td><Table.Td ta="end">{fmtQty(l.lost)}</Table.Td>
                <Table.Td ta="end" fw={600}>{fmtQty(l.inTransit)}</Table.Td><Table.Td ta="end">{fmtPrice(l.unitCost, currency)}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {(actions.receive || actions.sendBack || actions.closeShort) && (
        <Group justify="flex-end">
          {actions.closeShort && <Button variant="default" color="red" onClick={onCloseShort}>{t('inv.ship.closeShort')}</Button>}
          {actions.sendBack && <Button variant="default" onClick={onSendBack}>{t('inv.ship.sendBack')}</Button>}
          {actions.receive && <Button data-help="inv.ship.receive" onClick={onReceive}>{t('inv.ship.receive')}</Button>}
        </Group>
      )}
    </Stack>
  );
}

/** A shipment's page: loads it and opens the receive, send back and close short dialogs. */
export function ShipmentDialog({ id, currency, canTransact, onClose }: { id: string; currency: string; canTransact: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['shipment', id], queryFn: () => get<ShipmentDetail>(`/inventory/shipments/${id}`) });
  const [dialog, setDialog] = useState<'receive' | 'send-back' | 'close-short' | null>(null);
  return (
    <Modal opened onClose={onClose} title={t('inv.ship.title')} size="xl">
      {data && <ShipmentView shipment={data} currency={currency} actions={shipmentActions(data.actions, canTransact)}
        onReceive={() => setDialog('receive')} onSendBack={() => setDialog('send-back')} onCloseShort={() => setDialog('close-short')} />}
      {data && dialog === 'receive' && <ReceiveDialog shipment={data} onClose={() => setDialog(null)} />}
      {data && (dialog === 'send-back' || dialog === 'close-short') && <EndDialog shipment={data} kind={dialog} onClose={() => setDialog(null)} />}
    </Modal>
  );
}

/** Receiving works per line: a quantity for each, what is still in transit to start with. */
export function ReceiveDialog({ shipment, onClose }: { shipment: ShipmentDetail; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const open = shipment.lines.filter((l) => l.inTransit > 0);
  const [typed, setTyped] = useState<Record<string, number | ''>>({});
  const [date, setDate] = useState<Date | string | null>(new Date());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const send = async () => {
    setBusy(true); setError(null);
    try {
      await post(`/inventory/shipments/${shipment.id}/receive`, receiveBody(open, typed, toIsoDate(date)));
      notifySuccess(t('inv.ship.receivedDone'));
      await refreshStock(qc);
      onClose();
    } catch (e) { if (e instanceof ApiError) setError(e.message); else notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={t('inv.ship.receive')} size="lg">
      <Stack>
        <Text fz="sm" c="dimmed">{t('inv.ship.receiveHint')}</Text>
        <DateInput label={t('inv.date')} required maxDate={new Date()} valueFormat="DD MMM YYYY" value={date} onChange={setDate} />
        {open.map((l) => (
          <Group key={l.id} justify="space-between" wrap="nowrap">
            <div><Text fz="sm" fw={600}>{l.partNumber}</Text><Text fz="xs" c="dimmed">{l.partName} · {t('inv.ship.stillInTransit', { qty: fmtQty(l.inTransit), unit: l.unit })}</Text></div>
            <NumberInput w={120} min={0} max={l.inTransit} decimalScale={3} aria-label={t('inv.quantity')} value={typed[l.id] ?? l.inTransit}
              onChange={(v) => setTyped((x) => ({ ...x, [l.id]: v === '' ? '' : Number(v) }))} />
          </Group>
        ))}
        {error && <Alert color="red" p="xs">{error}</Alert>}
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button loading={busy} onClick={send}>{t('inv.ship.receive')}</Button></Group>
      </Stack>
    </Modal>
  );
}

/** Send back or close short: both act on everything still in transit, and closing short needs the reason for the loss. */
export function EndDialog({ shipment, kind, onClose }: { shipment: ShipmentDetail; kind: 'send-back' | 'close-short'; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [date, setDate] = useState<Date | string | null>(new Date());
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const send = async () => {
    setBusy(true); setError(null);
    try {
      await post(`/inventory/shipments/${shipment.id}/${kind}`, kind === 'close-short' ? { date: toIsoDate(date), reason } : { date: toIsoDate(date) });
      notifySuccess(t(kind === 'close-short' ? 'inv.ship.closedDone' : 'inv.ship.sentBackDone'));
      await refreshStock(qc);
      onClose();
    } catch (e) { if (e instanceof ApiError) setError(e.message); else notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={t(kind === 'close-short' ? 'inv.ship.closeShort' : 'inv.ship.sendBack')}>
      <Stack>
        <Text fz="sm" c="dimmed">{t(kind === 'close-short' ? 'inv.ship.closeShortHint' : 'inv.ship.sendBackHint')}</Text>
        <DateInput label={t('inv.date')} required maxDate={new Date()} valueFormat="DD MMM YYYY" value={date} onChange={setDate} />
        {kind === 'close-short' && <Textarea label={t('inv.reason')} required autosize minRows={2} value={reason} onChange={(e) => setReason(e.currentTarget.value)} />}
        {error && <Alert color="red" p="xs">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button loading={busy} color={kind === 'close-short' ? 'red' : undefined} onClick={send}>{t(kind === 'close-short' ? 'inv.ship.closeShort' : 'inv.ship.sendBack')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
