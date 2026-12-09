import { useState } from 'react';
import { Badge, Button, Card, Group, SimpleGrid, Stack, Table, Text } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { CycleStoreView } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { fmtDate, fmtNumber, fmtPrice, notifyError } from '@/components/utils';
import { CountDrawer } from './CountsAndShortages';
import { abcColor } from './InventoryPage';
import { useRecalculateClasses } from './useRecalculateClasses';
import { helpFirst } from '@/help/shell/anchor';

/** The next weeks of one store's cycle view: each week's first day and how many lines of each class fall due. */
export function weekRows(view: CycleStoreView): { week: string; a: number; b: number; c: number }[] {
  return view.nextWeeks.map((w) => ({ week: w.weekStart, a: w.a, b: w.b, c: w.c }));
}

/** Inventory › Cycle counts (0.34.0): per store what is due and overdue today, the next four weeks by class, and the class split. */
export function CycleCountsTab() {
  const { t } = useTranslation();
  const { me, can } = useAuth();
  const qc = useQueryClient();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const recalc = useRecalculateClasses();
  const [open, setOpen] = useState<string | null>(null);
  const { data, isFetching } = useQuery({ queryKey: ['cycle-counts'], queryFn: () => get<CycleStoreView[]>('/inventory/cycle-counts') });
  // Opens the store's open cycle count, or starts today's; the server says when nothing is due.
  const start = useMutation({
    mutationFn: (storeId: string) => post<{ countId: string }>(`/inventory/cycle-counts/${storeId}/start`, {}),
    onSuccess: (r) => { setOpen(r.countId); void qc.invalidateQueries({ queryKey: ['cycle-counts'] }); void qc.invalidateQueries({ queryKey: ['stock-counts'] }); },
    onError: notifyError,
  });
  // Each store shows Count today or Continue: the first store to show each carries that anchor, once.
  const stores = data ?? [];
  const firstToday = stores.findIndex((s) => !s.openCycleCountId);
  const firstContinue = stores.findIndex((s) => !!s.openCycleCountId);
  return (
    <Stack>
      <Group justify="space-between" align="flex-start">
        <Text c="dimmed" fz="sm" maw={720}>{t('inv.cycle.hint')}</Text>
        {can(P.inventoryManage) && <Button variant="default" loading={recalc.isPending} onClick={() => recalc.mutate()}>{t('inv.abc.recalculate')}</Button>}
      </Group>
      {!isFetching && !data?.length && <Text c="dimmed" ta="center" py="xl">{t('common.noRecords')}</Text>}
      {stores.map((s, i) => (
        <Card key={s.storeId} {...helpFirst(i, 'inv.cycle.list')} withBorder p="md">
          <Group justify="space-between" mb="sm">
            <Stack gap={0}>
              <Text fw={600}>{s.code} · {s.name}</Text>
              <Text fz="xs" c="dimmed">{t('inv.cycle.dailyLines', { count: s.dailyLines })}</Text>
            </Stack>
            {can(P.inventoryTransact) && (s.openCycleCountId
              ? <Button {...helpFirst(i === firstContinue ? 0 : 1, 'inv.cycle.continue')} loading={start.isPending && start.variables === s.storeId} onClick={() => setOpen(s.openCycleCountId)}>{t('inv.cycle.continue')}</Button>
              : <Button {...helpFirst(i === firstToday ? 0 : 1, 'inv.cycle.today')} loading={start.isPending && start.variables === s.storeId} onClick={() => start.mutate(s.storeId)}>{t('inv.cycle.countToday')}</Button>)}
          </Group>
          <SimpleGrid cols={{ base: 2, sm: 4 }} mb="md">
            <Stack gap={0}><Text fz="xs" c="dimmed">{t('inv.cycle.dueToday')}</Text><Text fz="xl" fw={600}>{fmtNumber(s.dueToday)}</Text></Stack>
            <Stack gap={0}><Text fz="xs" c="dimmed">{t('inv.cycle.overdue')}</Text><Text fz="xl" fw={600} c={s.overdue ? 'red' : undefined}>{fmtNumber(s.overdue)}</Text></Stack>
          </SimpleGrid>
          <SimpleGrid cols={{ base: 1, md: 2 }} spacing="lg">
            <Table verticalSpacing={4} aria-label={t('inv.cycle.nextWeeks')}>
              <Table.Thead><Table.Tr>
                <Table.Th>{t('inv.cycle.week')}</Table.Th>
                {(['A', 'B', 'C'] as const).map((c) => <Table.Th key={c} ta="end">{c}</Table.Th>)}
              </Table.Tr></Table.Thead>
              <Table.Tbody>
                {weekRows(s).map((w) => (
                  <Table.Tr key={w.week}>
                    <Table.Td>{fmtDate(w.week)}</Table.Td>
                    <Table.Td ta="end">{fmtNumber(w.a)}</Table.Td><Table.Td ta="end">{fmtNumber(w.b)}</Table.Td><Table.Td ta="end">{fmtNumber(w.c)}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
            <Table verticalSpacing={4} aria-label={t('inv.cycle.classSummary')}>
              <Table.Thead><Table.Tr>
                <Table.Th>{t('inv.abc.class')}</Table.Th><Table.Th ta="end">{t('inv.cycle.parts')}</Table.Th><Table.Th ta="end">{t('inv.value')}</Table.Th>
              </Table.Tr></Table.Thead>
              <Table.Tbody>
                {([['A', s.summary.a, s.summary.valueA], ['B', s.summary.b, s.summary.valueB], ['C', s.summary.c, s.summary.valueC]] as const).map(([c, n, v]) => (
                  <Table.Tr key={c}>
                    <Table.Td><Badge variant="light" color={abcColor(c)} radius="sm">{c}</Badge></Table.Td>
                    <Table.Td ta="end">{fmtNumber(n)}</Table.Td><Table.Td ta="end">{fmtPrice(v, currency)}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </SimpleGrid>
        </Card>
      ))}
      <CountDrawer id={open} onClose={() => { setOpen(null); void qc.invalidateQueries({ queryKey: ['cycle-counts'] }); }} />
    </Stack>
  );
}
