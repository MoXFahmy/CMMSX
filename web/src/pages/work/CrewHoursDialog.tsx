import { useMemo } from 'react';
import { Button, Checkbox, Group, Modal, NumberInput, SimpleGrid, Stack, Text, Textarea } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useForm } from '@mantine/form';
import dayjs from 'dayjs';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import type { WorkOrderDetail } from '@/api/types';
import { useEmployees } from '@/components/EmployeePicker';
import { useTeams } from '@/components/teams';
import { handleFormError, notifySuccess, toIsoDate } from '@/components/utils';

/** The people on a job's crew: its assignees and the members of its team, each once, assignees first. */
export function crewPeople(w: Pick<WorkOrderDetail, 'assignees' | 'teamId'>, teamMemberIds: string[], names: Map<string, string>): { id: string; name: string }[] {
  const ids = [...new Set([...w.assignees.map((a) => a.employeeId), ...teamMemberIds])];
  const assigned = new Map(w.assignees.map((a) => [a.employeeId, a.fullName]));
  return ids.map((id) => ({ id, name: assigned.get(id) ?? names.get(id) ?? id }));
}

/** The body of `POST /work-orders/{id}/labor/crew`: the same hours for each person ticked, who is paid at their own rate. */
export const crewBody = (v: { workDate: Date | null; hours: number | ''; overtimeHours: number | ''; notes: string; ticked: string[] }) => ({
  workDate: toIsoDate(v.workDate), hours: v.hours || 0, overtimeHours: v.overtimeHours || 0, notes: v.notes.trim() || null, rows: v.ticked.map((employeeId) => ({ employeeId })),
});

/**
 * Logs the same hours for the whole crew at once (0.41.0): tick the people who worked, set the date and hours, and one labor line is logged for each at
 * their own hourly rate. Needs workorders.execute. A refusal of the crew itself (nobody ticked, someone not on the crew) shows under the list.
 */
export function CrewHoursDialog({ w, onClose, onDone }: { w: WorkOrderDetail; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const { data: people } = useEmployees(w.siteId);
  const { data: teams } = useTeams(w.siteId);
  const names = useMemo(() => new Map((people ?? []).map((p) => [p.id, p.fullName])), [people]);
  const crew = useMemo(() => crewPeople(w, (teams ?? []).find((x) => x.id === w.teamId)?.memberIds ?? [], names), [w, teams, names]);
  const form = useForm({ initialValues: { workDate: new Date() as Date | null, hours: 8 as number | '', overtimeHours: 0 as number | '', notes: '', ticked: w.assignees.map((a) => a.employeeId) } });
  const submit = form.onSubmit(async (v) => {
    try {
      const r = await post<{ logged: number }>(`/work-orders/${w.id}/labor/crew`, crewBody(v));
      notifySuccess(t('qual.crewHours.logged', { count: r.logged }));
      onClose();
      await onDone();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened onClose={onClose} title={t('qual.crewHours.title')}>
      <form onSubmit={submit}><Stack gap="sm">
        <Text fz="sm" c="dimmed">{t('qual.crewHours.hint')}</Text>
        <DateInput label={t('qual.crewHours.date')} required valueFormat="DD MMM YYYY" maxDate={dayjs().add(1, 'day').toDate()} {...form.getInputProps('workDate')} />
        <SimpleGrid cols={2}>
          <NumberInput label={t('qual.crewHours.hours')} min={0} max={24} step={0.25} decimalScale={2} {...form.getInputProps('hours')} />
          <NumberInput label={t('qual.crewHours.overtime')} min={0} max={24} step={0.25} decimalScale={2} {...form.getInputProps('overtimeHours')} />
        </SimpleGrid>
        {crew.length === 0 ? <Text fz="sm" c="dimmed">{t('qual.crewHours.noCrew')}</Text> : (
          <Checkbox.Group label={t('qual.crewHours.people')} error={form.errors.rows} value={form.values.ticked} onChange={(x) => form.setFieldValue('ticked', x)}>
            <Stack gap={6} mt={6}>{crew.map((p) => <Checkbox key={p.id} value={p.id} label={p.name} />)}</Stack>
          </Checkbox.Group>
        )}
        <Textarea label={t('qual.crewHours.notes')} autosize {...form.getInputProps('notes')} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button type="submit" loading={form.submitting} disabled={form.values.ticked.length === 0}>{t('qual.crewHours.log')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
