import { useMemo, useState } from 'react';
import { Alert, Anchor, Button, Card, Group, Select, Table, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link, Navigate, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { helpFirst } from '@/help/shell/anchor';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { StatusChip } from '@/components/StatusChip';
import { ToolCheckoutDialog } from '@/components/tools/ToolCheckoutDialog';
import { ToolMoveDialog, type ToolMove } from '@/components/tools/ToolMoveDialog';
import { useOrgTime } from '@/components/zoned';
import { filterRows, stateLabel, stateTone, toolActions, toolsStateParam, TOOL_STATES, type ToolRow } from './toolsPage';

/** Inventory › Tools (0.41.0): every tool unit with its state, where it is or who has it. Needs inventory.view; checking out and returning need inventory.transact. */
export function ToolsPage() {
  const { can } = useAuth();
  return can(P.inventoryView) ? <ToolsList /> : <Navigate to="/inventory" replace />;
}

function ToolsList() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { at: fmtDateTime } = useOrgTime();
  const [params, setParams] = useSearchParams();
  const state = toolsStateParam(params.get('state'));
  const storeId = params.get('storeId');
  const partId = params.get('partId');
  const set = (patch: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
    setParams(next, { replace: true });
  };
  const { data, isLoading, isError, error, refetch } = useQuery({ queryKey: ['tools', 'list'], queryFn: () => get<ToolRow[]>('/tools') });
  const rows = useMemo(() => filterRows(data ?? [], { storeId, state, partId }), [data, storeId, state, partId]);
  const stores = useMemo(() => [...new Map((data ?? []).filter((r) => r.storeId).map((r) => [r.storeId!, `${r.storeCode ?? ''} · ${r.storeName ?? ''}`])).entries()].map(([value, label]) => ({ value, label })), [data]);
  const tools = useMemo(() => [...new Map((data ?? []).map((r) => [r.partId, `${r.partNumber} · ${r.partName}`])).entries()].map(([value, label]) => ({ value, label })), [data]);
  const canTransact = can(P.inventoryTransact);
  const [checkingOut, setCheckingOut] = useState<ToolRow | null>(null);
  const [move, setMove] = useState<ToolMove | null>(null);
  // Each action shows only on the rows that allow it: the first such row carries that anchor, once.
  const firstFor = (a: 'checkout' | 'return' | 'lost') => rows.findIndex((r) => toolActions(r, canTransact).includes(a));
  const firstCheckout = firstFor('checkout');
  const firstReturn = firstFor('return');
  const firstLost = firstFor('lost');
  return (
    <>
      <PageHeader crumbs={[{ label: t('inv.title'), to: '/inventory' }, { label: t('qual.tools.title') }]} title={t('qual.tools.title')} subtitle={t('qual.tools.subtitle')} />
      <Card p={0}>
        <Group p="md" gap="sm" wrap="wrap">
          <Select data-help="inv.tools.overdue" size="xs" w={170} clearable placeholder={t('qual.tools.allStates')} aria-label={t('common.status')} value={state ?? null} onChange={(v) => set({ state: v })}
            data={TOOL_STATES.map((s) => ({ value: s, label: stateLabel(s, t) }))} />
          <Select size="xs" w={200} clearable searchable placeholder={t('qual.tools.allStores')} aria-label={t('inv.store')} value={storeId} onChange={(v) => set({ storeId: v })} data={stores} />
          <Select size="xs" w={220} clearable searchable placeholder={t('qual.tools.allTools')} aria-label={t('qual.tools.tool')} value={partId} onChange={(v) => set({ partId: v })} data={tools} />
        </Group>
        {/* A failed read says so, with a retry: an empty list would read as "no tools". */}
        {isError && <Alert m="md" mt={0} color="red" variant="light" role="alert"><Group justify="space-between"><Text fz="sm">{error instanceof Error ? error.message : t('qual.tools.loadFailed')}</Text><Button size="xs" variant="default" onClick={() => void refetch()}>{t('qual.tools.retry')}</Button></Group></Alert>}
        <Table.ScrollContainer minWidth={820}>
          <Table verticalSpacing="sm" highlightOnHover>
            <Table.Thead><Table.Tr>
              <Table.Th>{t('qual.tools.tool')}</Table.Th><Table.Th>{t('qual.tools.unit')}</Table.Th><Table.Th>{t('common.status')}</Table.Th><Table.Th>{t('qual.tools.where')}</Table.Th>
              <Table.Th>{t('qual.tools.outAt')}</Table.Th><Table.Th>{t('qual.tools.dueBack')}</Table.Th><Table.Th w={canTransact ? 190 : 0} />
            </Table.Tr></Table.Thead>
            <Table.Tbody>
              {!isLoading && !isError && rows.length === 0 && <Table.Tr><Table.Td colSpan={7}><Text c="dimmed" ta="center" py="md">{t('qual.tools.noTools')}</Text></Table.Td></Table.Tr>}
              {rows.map((r, i) => {
                const actions = toolActions(r, canTransact);
                const held = r.state === 'out' || r.state === 'overdue';
                return (
                  <Table.Tr key={r.unitId}>
                    <Table.Td><Anchor {...helpFirst(i, 'inv.tools.first')} component={Link} to={`/inventory/parts/${r.partId}`} fz="sm" fw={600}>{r.partNumber}</Anchor><Text fz="xs" c="dimmed">{r.partName}</Text></Table.Td>
                    <Table.Td><Anchor component={Link} to={`/assets/${r.unitId}`} fz="sm" fw={600}>{r.serialNumber ?? r.unitNumber}</Anchor><Text fz="xs" c="dimmed">{r.unitNumber}</Text></Table.Td>
                    <Table.Td><StatusChip tone={stateTone(r.state)} label={stateLabel(r.state, t)} /></Table.Td>
                    <Table.Td>
                      {held ? <>
                        <Text fz="sm">{r.holder ?? '—'}</Text>
                        {r.workOrderId && <Anchor component={Link} to={`/work-orders/${r.workOrderId}`} fz="xs">{r.workOrderNumber}</Anchor>}
                      </> : r.state === 'lost' ? <Text fz="sm">{r.holder ?? '—'}</Text>
                        : <Text fz="sm">{r.storeCode ? `${r.storeCode}${r.storeName ? ` · ${r.storeName}` : ''}` : '—'}</Text>}
                    </Table.Td>
                    <Table.Td><Text fz="sm">{held || r.state === 'lost' ? fmtDateTime(r.outAt) : '—'}</Text></Table.Td>
                    <Table.Td>{held ? <Text fz="sm" c={r.state === 'overdue' ? 'red' : undefined} fw={r.state === 'overdue' ? 600 : undefined}>{fmtDateTime(r.dueBackAt)}</Text>
                      : r.state === 'lost' ? <Text fz="sm" c="dimmed">{fmtDateTime(r.lostAt)}</Text> : '—'}</Table.Td>
                    <Table.Td>{actions.length > 0 && <Group gap={6} justify="flex-end" wrap="nowrap">
                      {actions.includes('checkout') && <Button {...helpFirst(i === firstCheckout ? 0 : 1, 'inv.tools.checkout')} size="compact-xs" variant="light" onClick={() => setCheckingOut(r)}>{t('qual.tools.checkout')}</Button>}
                      {actions.includes('return') && <Button {...helpFirst(i === firstReturn ? 0 : 1, 'inv.tools.return')} size="compact-xs" variant="light"
                        onClick={() => setMove({ kind: 'return', line: { checkoutId: r.checkoutId!, unitNumber: r.unitNumber, outAt: r.outAt! } })}>{t('qual.tools.return')}</Button>}
                      {actions.includes('lost') && <Button {...helpFirst(i === firstLost ? 0 : 1, 'inv.tools.lost')} size="compact-xs" variant="light" color="red"
                        onClick={() => setMove({ kind: 'lost', line: { checkoutId: r.checkoutId!, unitNumber: r.unitNumber, outAt: r.outAt! } })}>{t('qual.tools.lost')}</Button>}
                    </Group>}</Table.Td>
                  </Table.Tr>
                );
              })}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      </Card>
      {checkingOut && <ToolCheckoutDialog unit={{ id: checkingOut.unitId, label: checkingOut.unitNumber, storeId: checkingOut.storeId }} onClose={() => setCheckingOut(null)} onDone={async () => { setCheckingOut(null); await refetch(); }} />}
      {move && <ToolMoveDialog move={move} onClose={() => setMove(null)} onDone={async () => { setMove(null); await refetch(); }} />}
    </>
  );
}
