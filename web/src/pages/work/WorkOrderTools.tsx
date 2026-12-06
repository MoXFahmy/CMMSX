import { useMemo, useState } from 'react';
import { useDebouncedValue } from '@mantine/hooks';
import { ActionIcon, Badge, Button, Card, Group, Modal, NumberInput, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { DateTimePicker } from '@mantine/dates';
import { useForm } from '@mantine/form';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconEdit, IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { WorkOrderDetail } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmDelete } from '@/components/confirm';
import { useStores } from '@/components/PartPicker';
import { useEmployees } from '@/components/EmployeePicker';
import { fmtMoney, fmtQty, handleFormError, hoursText, notifyError, notifySuccess } from '@/components/utils';
import { useOrgTime, zonedPickerToIso } from '@/components/zoned';
import { MAX_PLANNED_HOURS, MAX_TOOL_QUANTITY, toolLookupParams } from '@/pages/people/qualifications';
import { changeHoursRequest, checkoutBody, defaultReturnHours, hoursRequired, MAX_TOOL_NOTES, plannedToolCost, planToolChoices, returnBody, timeOutHours, unitOptions, type PlannedToolLine, type ToolBack, type ToolOut, type ToolUnitRow } from './tools';

type Props = { w: WorkOrderDetail; onChange: () => Promise<void>; currency: string };
type ToolPart = { id: string; partNumber: string; name: string };
type Move = { kind: 'return' | 'lost' | 'change'; line: ToolOut | ToolBack };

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
  const [move, setMove] = useState<Move | null>(null);
  return (
    <Stack>
      <PlannedTools w={w} lines={tools.planned} canPlan={canPlan} currency={currency} onEdit={setPlanning} onChange={onChange} onPlan={() => setPlanning('new')} />
      <Card p={0}>
        <Group justify="space-between" p="md" wrap="wrap">
          <Text component="h3" fw={600}>{t('qual.tools.out')}</Text>
          {canTransact && <Button size="xs" variant="default" leftSection={<IconPlus size={14} />} onClick={() => setCheckingOut(true)}>{t('qual.tools.checkout')}</Button>}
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
      {checkingOut && <CheckoutDialog w={w} onClose={() => setCheckingOut(false)} onDone={async () => { setCheckingOut(false); await onChange(); }} />}
      {move && <MoveDialog move={move} onClose={() => setMove(null)} onDone={async () => { setMove(null); await onChange(); }} />}
    </Stack>
  );
}

function PlannedTools({ w, lines, canPlan, currency, onEdit, onChange, onPlan }: { w: WorkOrderDetail; lines: PlannedToolLine[]; canPlan: boolean; currency: string; onEdit: (l: PlannedToolLine) => void; onChange: () => Promise<void>; onPlan: () => void }) {
  const { t } = useTranslation();
  const remove = (l: PlannedToolLine) => confirmDelete(`${l.partNumber} · ${l.partName}`, async () => {
    try { await del(`/work-orders/${w.id}/tools/${l.id}`); notifySuccess(t('common.deleted')); await onChange(); } catch (e) { notifyError(e); }
  });
  return (
    <Card p={0}>
      <Group justify="space-between" p="md" wrap="wrap">
        <Text component="h3" fw={600}>{t('qual.tools.planned')}{lines.length > 0 && ` · ${fmtMoney(plannedToolCost(lines), currency)}`}</Text>
        {canPlan && <Button size="xs" leftSection={<IconPlus size={14} />} onClick={onPlan}>{t('qual.tools.plan')}</Button>}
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
  const storeOpts = useMemo(() => (stores ?? []).filter((s) => s.isActive).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` })), [stores]);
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
        <Select label={t('qual.tools.tool')} required searchable disabled={!!line} data={choices} searchValue={search} onSearchChange={setSearch} filter={({ options }) => options} nothingFoundMessage={t('common.noRecords')}
          {...form.getInputProps('partId')} onChange={(id) => { form.setFieldValue('partId', id); setPicked(choices.find((c) => c.value === id) ?? null); }} />
        <Select label={t('qual.tools.store')} placeholder={t('qual.tools.defaultStore')} clearable searchable data={storeOpts} {...form.getInputProps('storeId')} />
        <Group grow align="flex-start">
          <NumberInput label={t('qual.tools.quantity')} min={1} max={MAX_TOOL_QUANTITY} allowDecimal={false} {...form.getInputProps('quantity')} />
          <NumberInput label={t('qual.tools.plannedHours')} min={0} max={MAX_PLANNED_HOURS} step={0.25} decimalScale={2} {...form.getInputProps('plannedHours')} />
        </Group>
        <TextInput label={t('qual.tools.notes')} maxLength={MAX_TOOL_NOTES} {...form.getInputProps('notes')} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button type="submit">{t('common.save')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}

/** Check a tool out to the job, to a person if someone has it. Due back left empty is the end of today (the server's default). */
function CheckoutDialog({ w, onClose, onDone }: { w: WorkOrderDetail; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const { zone } = useOrgTime();
  const { data: units } = useQuery({ queryKey: ['tools', 'inCrib'], queryFn: () => get<ToolUnitRow[]>('/tools', { state: 'inCrib' }) });
  const { data: people } = useEmployees(w.siteId);
  const { data: stores } = useStores();
  // The server refuses a job at another site than the tool's, so only the tools in this site's stores are offered.
  const siteStoreCodes = useMemo(() => (stores ?? []).filter((x) => x.siteId === w.siteId).map((x) => x.code), [stores, w.siteId]);
  const form = useForm({ initialValues: { unitId: null as string | null, employeeId: (w.assignees[0]?.employeeId ?? null) as string | null, dueBackAt: null as string | null, notes: '' } });
  const submit = form.onSubmit(async (v) => {
    try {
      await post(`/tools/${v.unitId}/checkout`, checkoutBody({ employeeId: v.employeeId, workOrderId: w.id, dueBackAt: zonedPickerToIso(v.dueBackAt, zone), notes: v.notes }));
      notifySuccess(t('qual.tools.checkedOut'));
      await onDone();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened onClose={onClose} title={t('qual.tools.checkout')}>
      <form onSubmit={submit}><Stack gap="sm">
        <Text fz="sm" c="dimmed">{t('qual.tools.checkoutHint')}</Text>
        <Select label={t('qual.tools.checkoutUnit')} required searchable data={unitOptions(units, siteStoreCodes)} nothingFoundMessage={t('common.noRecords')} {...form.getInputProps('unitId')} />
        <Select label={t('qual.tools.checkoutPerson')} clearable searchable data={(people ?? []).map((e) => ({ value: e.id, label: e.fullName }))} {...form.getInputProps('employeeId')} />
        <DateTimePicker label={t('qual.tools.dueBack')} description={t('qual.tools.dueBackHint')} clearable {...form.getInputProps('dueBackAt')} />
        <TextInput label={t('qual.tools.notes')} maxLength={MAX_TOOL_NOTES} {...form.getInputProps('notes')} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button type="submit">{t('qual.tools.checkout')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}

/** Return, mark lost, or change the hours of a return. The hours start at the server's own rule (quarter hours, 12 h a day in the organization's zone). */
function MoveDialog({ move, onClose, onDone }: { move: Move; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const { zone } = useOrgTime();
  const line = move.line;
  const now = useMemo(() => new Date().toISOString(), []);
  const backAt = move.kind === 'change' ? (line as ToolBack).returnedAt ?? now : now;
  const zoneName = zone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const max = timeOutHours(line.outAt, backAt);
  const start = move.kind === 'change' ? (line as ToolBack).hours ?? 0 : defaultReturnHours(line.outAt, now, zoneName);
  const form = useForm({ initialValues: { hours: start as number | '', notes: '' } });
  const submit = form.onSubmit(async (v) => {
    // A change needs the hours (the server has no "no hours" for it): say so on the field.
    if (move.kind === 'change' && hoursRequired(v.hours)) { form.setFieldError('hours', t('common.required')); return; }
    try {
      if (move.kind === 'change') { const req = changeHoursRequest(line as ToolBack, Number(v.hours)); await put(req.url, req.body); }
      else await post(`/tools/checkouts/${line.checkoutId}/${move.kind === 'lost' ? 'lost' : 'return'}`, returnBody(v));
      notifySuccess(t(move.kind === 'change' ? 'qual.tools.changed' : move.kind === 'lost' ? 'qual.tools.markedLost' : 'qual.tools.returned'));
      await onDone();
    } catch (e) { handleFormError(form, e); }
  });
  const title = move.kind === 'change' ? 'qual.tools.changeTitle' : move.kind === 'lost' ? 'qual.tools.lostTitle' : 'qual.tools.returnTitle';
  return (
    <Modal opened onClose={onClose} title={t(title, { unit: line.unitNumber })}>
      <form onSubmit={submit}><Stack gap="sm">
        {move.kind === 'lost' && <Text fz="sm" c="dimmed">{t('qual.tools.lostHint')}</Text>}
        <NumberInput label={t('qual.tools.hours')} description={t('qual.tools.hoursHint', { max })} min={0} max={max} step={0.25} decimalScale={2} {...form.getInputProps('hours')} />
        {move.kind !== 'change' && <TextInput label={t('qual.tools.notes')} maxLength={MAX_TOOL_NOTES} {...form.getInputProps('notes')} />}
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button type="submit" color={move.kind === 'lost' ? 'red' : undefined}>{t(move.kind === 'change' ? 'common.save' : move.kind === 'lost' ? 'qual.tools.lost' : 'qual.tools.return')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
