import { useMemo, useState } from 'react';
import { useDebouncedValue } from '@mantine/hooks';
import { ActionIcon, Badge, Button, Card, Group, Modal, NumberInput, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconEdit, IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { WorkOrderDetail } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmDelete } from '@/components/confirm';
import { useStores } from '@/components/PartPicker';
import { fmtMoney, fmtQty, handleFormError, hoursText, notifyError, notifySuccess } from '@/components/utils';
import { ToolCheckoutDialog } from '@/components/tools/ToolCheckoutDialog';
import { ToolMoveDialog, type ToolMove } from '@/components/tools/ToolMoveDialog';
import { useOrgTime } from '@/components/zoned';
import { MAX_PLANNED_HOURS, MAX_TOOL_QUANTITY, toolLookupParams } from '@/pages/people/qualifications';
import { MAX_TOOL_NOTES, plannedToolCost, planToolChoices, toolStoreOptions, type PlannedToolLine } from './tools';

type Props = { w: WorkOrderDetail; onChange: () => Promise<void>; currency: string };
type ToolPart = { id: string; partNumber: string; name: string };

/**
 * The Tools tab of a work order (0.41.0): the tools planned for the job (a shortage warns in amber and never stops a save), those checked out to it now
 * (return, or mark lost) and those that have come back with the hours charged (change the hours). Planning needs workorders.edit and inventory.view;
 * checking out, returning and marking lost need inventory.transact. A tool's charge is a cost line that is changed here, not in the costs list.
 */
export function WorkOrderTools({ w, onChange, currency }: Props) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { at: fmtDateTime } = useOrgTime();
  const tools = w.tools ?? { planned: [], out: [], returned: [] };
  const locked = w.status === 'Closed' || w.status === 'Cancelled';
  const canPlan = can(P.woEdit) && can(P.inventoryView) && (w.status === 'Open' || w.status === 'InProgress' || w.status === 'OnHold');
  const canTransact = can(P.inventoryTransact) && !locked;
  const [planning, setPlanning] = useState<PlannedToolLine | 'new' | null>(null);
  const [checkingOut, setCheckingOut] = useState(false);
  const [move, setMove] = useState<ToolMove | null>(null);
  return (
    <Stack>
      <PlannedTools w={w} lines={tools.planned} canPlan={canPlan} currency={currency} onEdit={setPlanning} onChange={onChange} onPlan={() => setPlanning('new')} />
      <Card p={0}>
        <Group justify="space-between" p="md" wrap="wrap">
          <Text component="h3" fw={600}>{t('qual.tools.out')}</Text>
          {canTransact && <Button data-help="wo.tools.checkout" size="xs" variant="default" leftSection={<IconPlus size={14} />} onClick={() => setCheckingOut(true)}>{t('qual.tools.checkout')}</Button>}
        </Group>
        {tools.out.length === 0 ? <Text c="dimmed" fz="sm" p="md" pt={0}>{t('qual.tools.noOut')}</Text> : (
          <Table.ScrollContainer minWidth={560}><Table verticalSpacing="xs">
            <Table.Thead><Table.Tr><Table.Th>{t('qual.tools.unit')}</Table.Th><Table.Th>{t('qual.tools.heldBy')}</Table.Th><Table.Th>{t('qual.tools.outAt')}</Table.Th><Table.Th>{t('qual.tools.dueBack')}</Table.Th><Table.Th w={canTransact ? 190 : 0} /></Table.Tr></Table.Thead>
            <Table.Tbody>{tools.out.map((o) => (
              <Table.Tr key={o.checkoutId}>
                <Table.Td><Text fz="sm" fw={500}>{o.partName}</Text><Text fz="xs" c="dimmed">{o.unitNumber}</Text></Table.Td>
                <Table.Td>{o.employeeName ?? '—'}</Table.Td>
                <Table.Td>{fmtDateTime(o.outAt)}</Table.Td>
                <Table.Td>{fmtDateTime(o.dueBackAt)}</Table.Td>
                <Table.Td>{canTransact && <Group gap={6} justify="flex-end" wrap="nowrap">
                  <Button size="compact-xs" variant="light" onClick={() => setMove({ kind: 'return', line: o })}>{t('qual.tools.return')}</Button>
                  <Button size="compact-xs" variant="light" color="red" onClick={() => setMove({ kind: 'lost', line: o })}>{t('qual.tools.lost')}</Button>
                </Group>}</Table.Td>
              </Table.Tr>))}</Table.Tbody>
          </Table></Table.ScrollContainer>
        )}
      </Card>
      <Card p={0}>
        <Group p="md"><Text component="h3" fw={600}>{t('qual.tools.back')}</Text></Group>
        {tools.returned.length === 0 ? <Text c="dimmed" fz="sm" p="md" pt={0}>{t('qual.tools.noBack')}</Text> : (
          <Table.ScrollContainer minWidth={640}><Table verticalSpacing="xs">
            <Table.Thead><Table.Tr><Table.Th>{t('qual.tools.unit')}</Table.Th><Table.Th>{t('qual.tools.heldBy')}</Table.Th><Table.Th>{t('qual.tools.outAt')}</Table.Th><Table.Th>{t('qual.tools.returnedAt')}</Table.Th>
              <Table.Th ta="end">{t('qual.tools.hours')}</Table.Th><Table.Th ta="end">{t('qual.tools.charge')}</Table.Th><Table.Th w={canTransact ? 120 : 0} /></Table.Tr></Table.Thead>
            <Table.Tbody>{tools.returned.map((r) => (
              <Table.Tr key={r.checkoutId}>
                <Table.Td><Text fz="sm" fw={500}>{r.partName}</Text><Text fz="xs" c="dimmed">{r.unitNumber}</Text></Table.Td>
                <Table.Td>{r.employeeName ?? '—'}</Table.Td>
                <Table.Td>{fmtDateTime(r.outAt)}</Table.Td>
                <Table.Td>{r.lostAt ? <Group gap={4} wrap="nowrap"><Badge size="xs" color="red" variant="light">{t('qual.tools.wasLost')}</Badge>{fmtDateTime(r.lostAt)}</Group> : fmtDateTime(r.returnedAt)}</Table.Td>
                <Table.Td ta="end">{r.hours === null ? '—' : hoursText(r.hours)}</Table.Td>
                <Table.Td ta="end">{r.charge === null ? <Text span fz="xs" c="dimmed">{t('qual.tools.notCharged')}</Text> : fmtMoney(r.charge, currency)}</Table.Td>
                <Table.Td>{canTransact && !r.lostAt && <Button size="compact-xs" variant="subtle" onClick={() => setMove({ kind: 'change', line: r })}>{t('qual.tools.changeHours')}</Button>}</Table.Td>
              </Table.Tr>))}</Table.Tbody>
          </Table></Table.ScrollContainer>
        )}
      </Card>
      {planning && <PlanToolDialog w={w} line={planning === 'new' ? null : planning} onClose={() => setPlanning(null)} onDone={async () => { setPlanning(null); await onChange(); }} />}
      {checkingOut && <ToolCheckoutDialog job={{ id: w.id, siteId: w.siteId, assigneeId: w.assignees[0]?.employeeId ?? null }} onClose={() => setCheckingOut(false)} onDone={async () => { setCheckingOut(false); await onChange(); }} />}
      {move && <ToolMoveDialog move={move} onClose={() => setMove(null)} onDone={async () => { setMove(null); await onChange(); }} />}
    </Stack>
  );
}

function PlannedTools({ w, lines, canPlan, currency, onEdit, onChange, onPlan }: { w: WorkOrderDetail; lines: PlannedToolLine[]; canPlan: boolean; currency: string; onEdit: (l: PlannedToolLine) => void; onChange: () => Promise<void>; onPlan: () => void }) {
  const { t } = useTranslation();
  const remove = (l: PlannedToolLine) => confirmDelete(`${l.partNumber} · ${l.partName}`, async () => {
    try { await del(`/work-orders/${w.id}/tools/${l.id}`); notifySuccess(t('common.deleted')); await onChange(); } catch (e) { notifyError(e); }
  });
  return (
    <Card data-help="wo.tools.list" p={0}>
      <Group justify="space-between" p="md" wrap="wrap">
        <Text component="h3" fw={600}>{t('qual.tools.planned')}{lines.length > 0 && ` · ${fmtMoney(plannedToolCost(lines), currency)}`}</Text>
        {canPlan && <Button data-help="wo.tools.add" size="xs" leftSection={<IconPlus size={14} />} onClick={onPlan}>{t('qual.tools.plan')}</Button>}
      </Group>
      {lines.length === 0 ? <Text c="dimmed" fz="sm" p="md" pt={0}>{t('qual.tools.noPlanned')}</Text> : (
        <Table.ScrollContainer minWidth={620}><Table verticalSpacing="xs">
          <Table.Thead><Table.Tr><Table.Th>{t('qual.tools.tool')}</Table.Th><Table.Th ta="end">{t('qual.tools.quantity')}</Table.Th><Table.Th ta="end">{t('qual.tools.plannedHours')}</Table.Th>
            <Table.Th ta="end">{t('qual.tools.rate')}</Table.Th><Table.Th ta="end">{t('qual.tools.plannedCost')}</Table.Th><Table.Th w={canPlan ? 80 : 0} /></Table.Tr></Table.Thead>
          <Table.Tbody>{lines.map((l) => (
            <Table.Tr key={l.id}>
              <Table.Td>
                <Text fz="sm" fw={500}>{l.partNumber} · {l.partName}</Text>
                {l.storeCode && <Text fz="xs" c="dimmed">{l.storeCode}</Text>}
                {/* A shortage only warns: it never stops the tool being planned. The sentence is the server's, in the reader's language. */}
                {l.shortage && <Text fz="xs" c="yellow.8">{l.shortage}</Text>}
              </Table.Td>
              <Table.Td ta="end">{fmtQty(l.quantity)}</Table.Td>
              <Table.Td ta="end">{l.plannedHours === null ? '—' : hoursText(l.plannedHours)}</Table.Td>
              <Table.Td ta="end">{fmtMoney(l.rate, currency)}</Table.Td>
              <Table.Td ta="end">{fmtMoney(l.plannedCost, currency)}</Table.Td>
              <Table.Td>{canPlan && <Group gap={2} justify="flex-end" wrap="nowrap">
                <ActionIcon variant="subtle" color="gray" aria-label={t('common.edit')} onClick={() => onEdit(l)}><IconEdit size={16} /></ActionIcon>
                <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => remove(l)}><IconTrash size={16} /></ActionIcon>
              </Group>}</Table.Td>
            </Table.Tr>))}</Table.Tbody>
        </Table></Table.ScrollContainer>
      )}
    </Card>
  );
}

/** Plan a tool (or change a planned one): the tool part, the store to take it from, how many and the hours it is planned to be used. */
function PlanToolDialog({ w, line, onClose, onDone }: { w: WorkOrderDetail; line: PlannedToolLine | null; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const { data: stores } = useStores();
  const [search, setSearch] = useState('');
  const [debounced] = useDebouncedValue(search, 250);
  const { data: parts } = useQuery({ queryKey: ['parts', 'lookup', 'tool', debounced], queryFn: () => get<ToolPart[]>('/parts/lookup', toolLookupParams(debounced)) });
  const form = useForm({ initialValues: { partId: line?.partId ?? null as string | null, storeId: line?.storeId ?? null as string | null, quantity: line?.quantity ?? 1 as number | '', plannedHours: line?.plannedHours ?? '' as number | '', notes: line?.notes ?? '' } });
  // The chosen tool stays in the options whatever the search text becomes (picking a tool makes its label the next search, which finds nothing).
  const [picked, setPicked] = useState<{ value: string; label: string } | null>(line ? { value: line.partId, label: `${line.partNumber} · ${line.partName}` } : null);
  const choices = useMemo(() => planToolChoices(parts, picked, (w.tools?.planned ?? []).filter((p) => p.id !== line?.id).map((p) => p.partId)), [parts, picked, w.tools, line]);
  const storeOpts = useMemo(() => toolStoreOptions(stores, w.siteId, line?.storeId), [stores, w.siteId, line]);
  const submit = form.onSubmit(async (v) => {
    const body = { partId: v.partId, storeId: v.storeId, quantity: v.quantity || 0, plannedHours: v.plannedHours === '' ? null : v.plannedHours, notes: v.notes.trim() || null };
    try {
      if (line) await put(`/work-orders/${w.id}/tools/${line.id}`, body); else await post(`/work-orders/${w.id}/tools`, body);
      notifySuccess(t('common.saved'));
      await onDone();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened onClose={onClose} title={t(line ? 'qual.tools.editPlanned' : 'qual.tools.plan')}>
      <form onSubmit={submit}><Stack gap="sm">
        <Select data-help="wo.tools.tool" label={t('qual.tools.tool')} required searchable disabled={!!line} data={choices} searchValue={search} onSearchChange={setSearch} filter={({ options }) => options} nothingFoundMessage={t('common.noRecords')}
          {...form.getInputProps('partId')} onChange={(id) => { form.setFieldValue('partId', id); setPicked(choices.find((c) => c.value === id) ?? null); }} />
        <Select label={t('qual.tools.store')} placeholder={t('qual.tools.defaultStore')} clearable searchable data={storeOpts} {...form.getInputProps('storeId')} />
        <Group grow align="flex-start">
          <NumberInput label={t('qual.tools.quantity')} min={1} max={MAX_TOOL_QUANTITY} allowDecimal={false} {...form.getInputProps('quantity')} />
          <NumberInput data-help="wo.tools.hours" label={t('qual.tools.plannedHours')} min={0} max={MAX_PLANNED_HOURS} step={0.25} decimalScale={2} {...form.getInputProps('plannedHours')} />
        </Group>
        <TextInput label={t('qual.tools.notes')} maxLength={MAX_TOOL_NOTES} {...form.getInputProps('notes')} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="wo.tools.save" type="submit">{t('common.save')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
