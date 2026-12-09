import { useState } from 'react';
import { Badge, Button, Card, Group, Select, Table, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconPlus } from '@tabler/icons-react';
import { get } from '@/api/client';
import { helpFirst } from '@/help/shell/anchor';
import { P, useAuth } from '@/auth/AuthContext';
import { useStores } from '@/components/PartPicker';
import { fmtDate, fmtPrice } from '@/components/utils';
import { NewShipmentDialog, ShipmentDialog, STATUS_COLOR } from './ShipmentDialogs';
import type { ShipmentRow, ShipmentStatus } from './transferMode';

const STATUSES: ShipmentStatus[] = ['InTransit', 'PartlyReceived', 'Received', 'Returned', 'Closed'];

/** The list as it reads: shipments with the value still in transit (at the cost each line shipped at). */
export function TransfersView({ rows, currency, onOpen }: { rows: ShipmentRow[]; currency: string; onOpen: (id: string) => void }) {
  const { t } = useTranslation();
  return (
    <Table.ScrollContainer minWidth={640}>
      <Table verticalSpacing="xs" highlightOnHover>
        <Table.Thead><Table.Tr>
          <Table.Th>{t('inv.ship.number')}</Table.Th><Table.Th>{t('inv.fromStore')}</Table.Th><Table.Th>{t('inv.toStore')}</Table.Th><Table.Th>{t('inv.ship.shippedOn')}</Table.Th>
          <Table.Th>{t('common.status')}</Table.Th><Table.Th ta="end">{t('inv.ship.lines')}</Table.Th><Table.Th ta="end">{t('inv.ship.valueInTransit')}</Table.Th>
        </Table.Tr></Table.Thead>
        <Table.Tbody>
          {rows.length === 0 && <Table.Tr><Table.Td colSpan={7}><Text c="dimmed" fz="sm" ta="center">{t('inv.ship.empty')}</Text></Table.Td></Table.Tr>}
          {rows.map((r, i) => (
            <Table.Tr key={r.id} {...helpFirst(i, 'inv.transfers.first')} style={{ cursor: 'pointer' }} onClick={() => onOpen(r.id)}>
              <Table.Td fw={600}>{r.number}</Table.Td>
              <Table.Td>{r.from ? `${r.from.code} · ${r.from.name}` : '—'}</Table.Td>
              <Table.Td>{r.to ? `${r.to.code} · ${r.to.name}` : '—'}</Table.Td>
              <Table.Td>{fmtDate(r.shippedOn)}</Table.Td>
              <Table.Td><Badge variant="light" color={STATUS_COLOR[r.status]}>{t(`inv.ship.status.${r.status}`)}</Badge></Table.Td>
              <Table.Td ta="end">{r.lines}</Table.Td>
              <Table.Td ta="end">{fmtPrice(r.valueInTransit, currency)}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

/** The Transfers tab: shipments from or to a store, by status, with the dialog to ship, receive, send back or close short. */
export function TransfersTab() {
  const { t } = useTranslation();
  const { me, can } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const canTransact = can(P.inventoryTransact);
  const { data: stores } = useStores();
  const [storeId, setStoreId] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [openId, setOpenId] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const { data } = useQuery({ queryKey: ['shipments', storeId, status], queryFn: () => get<ShipmentRow[]>('/inventory/shipments', { storeId: storeId ?? undefined, status: status ?? undefined }) });
  const inTransit = (data ?? []).reduce((sum, r) => sum + r.valueInTransit, 0);
  return (
    <Card p={0}>
      <Group justify="space-between" p="md" wrap="wrap">
        <Group>
          <Select placeholder={t('inv.ship.allStores')} clearable searchable w={220} value={storeId} onChange={setStoreId} data={(stores ?? []).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} />
          <Select placeholder={t('inv.ship.allStatuses')} clearable w={180} value={status} onChange={setStatus} data={STATUSES.map((s) => ({ value: s, label: t(`inv.ship.status.${s}`) }))} />
        </Group>
        <Group>
          <Text fz="sm">{t('inv.ship.valueInTransit')}: <b>{fmtPrice(inTransit, currency)}</b></Text>
          {canTransact && <Button data-help="inv.transfers.new" leftSection={<IconPlus size={16} />} onClick={() => setCreating(true)}>{t('inv.ship.new')}</Button>}
        </Group>
      </Group>
      <TransfersView rows={data ?? []} currency={currency} onOpen={setOpenId} />
      {openId && <ShipmentDialog id={openId} currency={currency} canTransact={canTransact} onClose={() => setOpenId(null)} />}
      {creating && <NewShipmentDialog defaultFromStoreId={storeId} onClose={() => setCreating(false)} />}
    </Card>
  );
}
