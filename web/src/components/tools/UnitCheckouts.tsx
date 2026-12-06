import { useState } from 'react';
import { Alert, Anchor, Button, Group, Loader, Table, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { StatusChip } from '@/components/StatusChip';
import { fmtPrice, hoursText } from '@/components/utils';
import { useOrgTime } from '@/components/zoned';
import { canCloseCheckout, checkoutStateLabel, checkoutStateTone, type UnitCheckout } from '@/pages/inventory/toolsPage';
import { ToolMoveDialog, type ToolMove } from './ToolMoveDialog';

/** A tool unit's checkouts, newest first (0.41.0): who had it and for which job, when it was due and came back, the hours and the charge; an open one can be returned or marked lost. */
export function UnitCheckouts({ unitId, unitNumber, currency }: { unitId: string; unitNumber: string; currency: string }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { at: fmtDateTime } = useOrgTime();
  const canTransact = can(P.inventoryTransact);
  const [move, setMove] = useState<ToolMove | null>(null);
  const { data, isLoading, isError, error, refetch } = useQuery({ queryKey: ['tools', 'checkouts', unitId], queryFn: () => get<UnitCheckout[]>(`/tools/units/${unitId}/checkouts`), enabled: can(P.inventoryView) });
  if (!can(P.inventoryView)) return null;
  if (isLoading) return <Group mt="lg" gap="xs"><Loader size="xs" /><Text fz="sm" c="dimmed">{t('common.loading')}</Text></Group>;
  if (isError || !data) return <Alert mt="lg" color="red" variant="light" role="alert"><Group justify="space-between"><Text fz="sm">{error instanceof Error ? error.message : t('qual.tools.loadFailed')}</Text><Button size="xs" variant="default" onClick={() => void refetch()}>{t('qual.tools.retry')}</Button></Group></Alert>;
  return (
    <>
      <Text fw={600} fz="sm" mt="lg" mb="xs">{t('qual.tools.checkouts')}</Text>
      {data.length === 0 ? <Text fz="sm" c="dimmed">{t('qual.tools.noCheckouts')}</Text> : (
        <Table.ScrollContainer minWidth={640}>
          <Table verticalSpacing={6}>
            <Table.Thead><Table.Tr>
              <Table.Th>{t('qual.tools.outAt')}</Table.Th><Table.Th>{t('qual.tools.heldBy')}</Table.Th><Table.Th>{t('common.status')}</Table.Th><Table.Th>{t('qual.tools.dueBack')}</Table.Th>
              <Table.Th>{t('qual.tools.returnedAt')}</Table.Th><Table.Th ta="end">{t('qual.tools.hours')}</Table.Th><Table.Th ta="end">{t('qual.tools.charge')}</Table.Th><Table.Th w={canTransact ? 170 : 0} />
            </Table.Tr></Table.Thead>
            <Table.Tbody>{data.map((c) => (
              <Table.Tr key={c.id}>
                <Table.Td><Text fz="sm">{fmtDateTime(c.outAt)}</Text>{c.outByName && <Text fz="xs" c="dimmed">{c.outByName}</Text>}</Table.Td>
                <Table.Td>{c.employeeName && <Text fz="sm">{c.employeeName}</Text>}
                  {c.workOrderId && <Anchor component={Link} to={`/work-orders/${c.workOrderId}`} fz="xs">{c.workOrderNumber}</Anchor>}
                  {!c.employeeName && !c.workOrderId && '—'}</Table.Td>
                <Table.Td><StatusChip tone={checkoutStateTone(c.state)} label={checkoutStateLabel(c.state, t)} /></Table.Td>
                <Table.Td><Text fz="sm" c={c.state === 'overdue' ? 'red' : undefined}>{fmtDateTime(c.dueBackAt)}</Text></Table.Td>
                <Table.Td><Text fz="sm">{c.lostAt ? fmtDateTime(c.lostAt) : c.returnedAt ? fmtDateTime(c.returnedAt) : '—'}</Text>{c.returnedByName && <Text fz="xs" c="dimmed">{c.returnedByName}</Text>}</Table.Td>
                <Table.Td ta="end">{c.hours == null ? '—' : hoursText(c.hours)}</Table.Td>
                <Table.Td ta="end">{c.charge == null ? '—' : fmtPrice(c.charge, currency)}</Table.Td>
                <Table.Td>{canCloseCheckout(c, canTransact) && <Group gap={6} justify="flex-end" wrap="nowrap">
                  <Button size="compact-xs" variant="light" onClick={() => setMove({ kind: 'return', line: { checkoutId: c.id, unitNumber, outAt: c.outAt } })}>{t('qual.tools.return')}</Button>
                  <Button size="compact-xs" variant="light" color="red" onClick={() => setMove({ kind: 'lost', line: { checkoutId: c.id, unitNumber, outAt: c.outAt } })}>{t('qual.tools.lost')}</Button>
                </Group>}</Table.Td>
              </Table.Tr>))}</Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
      {move && <ToolMoveDialog move={move} onClose={() => setMove(null)} onDone={async () => { setMove(null); await refetch(); }} />}
    </>
  );
}
