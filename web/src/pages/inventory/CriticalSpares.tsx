import { Badge, Card, Group, Loader, Stack, Table, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { fmtQty } from '@/components/utils';
import type { CriticalSpare, CriticalSpareStatus } from './stockLevels';

export const statusTone = (status: CriticalSpareStatus): 'teal' | 'orange' | 'red' => (status === 'Ok' ? 'teal' : status === 'BelowMinimum' ? 'orange' : 'red');

/** The status as a badge: OK, Below minimum or None held. */
export function SpareStatus({ status }: { status: CriticalSpareStatus }) {
  const { t } = useTranslation();
  return <Badge variant="light" color={statusTone(status)} style={{ textTransform: 'none' }}>{t(`stock.spare.status.${status}`)}</Badge>;
}

/** Why the part is critical: marked, or used on protected assets (up to the five the server names, and how many more). */
function WhyCritical({ spare }: { spare: CriticalSpare }) {
  const { t } = useTranslation();
  if (spare.classRule !== 'asset') return <Text fz="sm">{t('stock.spare.why.flag')}</Text>;
  const more = Math.max(0, spare.protectedAssetCount - spare.protectedAssets.length);
  return (
    <Stack gap={0}>
      <Text fz="sm">{t('stock.spare.why.asset')}</Text>
      <Text fz="xs" c="dimmed">{spare.protectedAssets.join(', ')}{more > 0 && ` ${t('stock.rule.more', { count: more })}`}</Text>
    </Stack>
  );
}

/** The critical spares check, one line per spare per site it must be held on (the phone scrolls sideways). */
export function CriticalSparesTable({ rows }: { rows: CriticalSpare[] }) {
  const { t } = useTranslation();
  return (
    <Card p={0} withBorder>
      <Table.ScrollContainer minWidth={1000}>
        <Table verticalSpacing="xs" fz="sm" highlightOnHover>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('stock.col.part')}</Table.Th>
              <Table.Th>{t('stock.spare.site')}</Table.Th>
              <Table.Th>{t('stock.spare.heldIn')}</Table.Th>
              <Table.Th ta="end">{t('stock.slow.onHand')}</Table.Th>
              <Table.Th ta="end">{t('stock.spare.required')}</Table.Th>
              <Table.Th>{t('common.status')}</Table.Th>
              <Table.Th>{t('stock.spare.whyCritical')}</Table.Th>
              <Table.Th ta="end">{t('stock.spare.lead')}</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((r) => (
              <Table.Tr key={`${r.partId}-${r.siteId}`} data-status={r.status}>
                <Table.Td><Text fw={600} fz="sm">{r.partNumber}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{r.partName}</Text></Table.Td>
                <Table.Td>{r.siteName}</Table.Td>
                <Table.Td>{r.stores.length === 0 ? <Text fz="sm" c="dimmed">—</Text> : r.stores.map((s) => <Text key={s.storeId} fz="sm">{s.storeName} <Text span fz="xs" c="dimmed">{fmtQty(s.onHand)}</Text></Text>)}</Table.Td>
                <Table.Td ta="end">{fmtQty(r.onHand)}</Table.Td>
                <Table.Td ta="end">{fmtQty(r.requiredMinimum)}</Table.Td>
                <Table.Td><SpareStatus status={r.status} /></Table.Td>
                <Table.Td><WhyCritical spare={r} /></Table.Td>
                <Table.Td ta="end">{t('stock.spare.days', { count: r.leadTimeDays })}</Table.Td>
              </Table.Tr>
            ))}
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={8}><Text c="dimmed" ta="center" py="md">{t('common.noRecords')}</Text></Table.Td></Table.Tr>}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

/** How many critical spares there are, and how many are below the minimum or not held. */
export function SpareSummary({ rows }: { rows: CriticalSpare[] }) {
  const { t } = useTranslation();
  const below = rows.filter((r) => r.status === 'BelowMinimum').length;
  const none = rows.filter((r) => r.status === 'NoneHeld').length;
  return <Text fz="sm" fw={600}>{t('stock.spare.summary', { count: rows.length, below, none })}</Text>;
}

/** Stock levels › Critical spares: whether each critical spare is held where it must be. */
export function CriticalSpares() {
  const { t } = useTranslation();
  const { data, isFetching } = useQuery({ queryKey: ['stock-levels', 'critical-spares'], queryFn: () => get<CriticalSpare[]>('/stock-optimisation/critical-spares') });
  const rows = data ?? [];
  return (
    <Stack>
      <Text c="dimmed" fz="sm" maw={760}>{t('stock.spare.hint')}</Text>
      {data && <Group gap="xs"><SpareSummary rows={rows} /></Group>}
      {isFetching && !data && <Group justify="center" py="xl"><Loader size="sm" /></Group>}
      {data && <CriticalSparesTable rows={rows} />}
    </Stack>
  );
}
