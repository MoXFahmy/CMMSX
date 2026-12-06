import { useMemo } from 'react';
import { Button, Checkbox, Group, Modal, NumberInput, SimpleGrid, Stack, Text, Textarea } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useForm } from '@mantine/form';
import dayjs from 'dayjs';
import { useTranslation } from 'react-i18next';
import { ApiError, post } from '@/api/client';
import type { WorkOrderDetail } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { useEmployees } from '@/components/EmployeePicker';
import { useTeams } from '@/components/teams';
import { handleFormError, notifySuccess } from '@/components/utils';
import { localToday } from '@/pages/reports/presets';
import { crewBody, crewPeople, crewRowErrors, type CrewValues, type OwnHours } from './crew';

/**
 * Logs the hours of the whole crew at once (0.41.0): tick the people who worked, set the date and hours, and one labor line is logged for each at
 * their own hourly rate. A ticked person's row can take their own hours and overtime (blank uses the shared ones). Needs workorders.execute.
 * A refusal of the crew itself (nobody ticked, someone not on the crew) shows under the list; a refusal of a person's own hours shows on their row.
 */
export function CrewHoursDialog({ w, onClose, onDone }: { w: WorkOrderDetail; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const { data: people } = useEmployees(w.siteId);
  const { data: teams } = useTeams(w.siteId);
  const names = useMemo(() => new Map((people ?? []).map((p) => [p.id, p.fullName])), [people]);
  const crew = useMemo(() => crewPeople(w, (teams ?? []).find((x) => x.id === w.teamId)?.memberIds ?? [], names), [w, teams, names]);
  const { me } = useAuth();
  // The organization's day, not the browser's: near midnight, or for someone in another zone, they differ.
  const today = dayjs(localToday(me?.tenant.settings.timeZone)).toDate();
  const form = useForm<CrewValues & { own: Record<string, OwnHours> }>({
    initialValues: { workDate: today, hours: 8, overtimeHours: 0, notes: '', rows: w.assignees.map((a) => a.employeeId), own: {} },
  });
  const submit = form.onSubmit(async (v) => {
    const body = crewBody(v);
    try {
      const r = await post<{ logged: number }>(`/work-orders/${w.id}/labor/crew`, body);
      notifySuccess(t('qual.crewHours.logged', { count: r.logged }));
      onClose();
      await onDone();
    } catch (e) {
      handleFormError(form, e);
      if (e instanceof ApiError) for (const [field, message] of Object.entries(crewRowErrors(e.fieldErrors, body.rows.map((x) => x.employeeId)))) form.setFieldError(field, message);
    }
  });
  const ownInput = (id: string, name: string, field: keyof OwnHours) => (
    <NumberInput size="xs" w={90} min={0} max={24} step={0.25} decimalScale={2} placeholder={String((field === 'hours' ? form.values.hours : form.values.overtimeHours) || 0)}
      aria-label={t(field === 'hours' ? 'qual.crewHours.ownHours' : 'qual.crewHours.ownOvertime', { name })}
      value={form.values.own[id]?.[field] ?? ''} error={form.errors[`own.${id}.${field}`]}
      onChange={(x) => {
        const was: OwnHours = form.values.own[id] ?? { hours: '', overtimeHours: '' };
        form.setFieldValue('own', { ...form.values.own, [id]: { ...was, [field]: typeof x === 'number' ? x : '' } });
      }} />
  );
  return (
    <Modal opened onClose={onClose} title={t('qual.crewHours.title')}>
      <form onSubmit={submit}><Stack gap="sm">
        <Text fz="sm" c="dimmed">{t('qual.crewHours.hint')}</Text>
        <DateInput label={t('qual.crewHours.date')} required valueFormat="DD MMM YYYY" maxDate={dayjs(today).add(1, 'day').toDate()} {...form.getInputProps('workDate')} />
        <SimpleGrid cols={2}>
          <NumberInput label={t('qual.crewHours.hours')} min={0} max={24} step={0.25} decimalScale={2} {...form.getInputProps('hours')} />
          <NumberInput label={t('qual.crewHours.overtime')} min={0} max={24} step={0.25} decimalScale={2} {...form.getInputProps('overtimeHours')} />
        </SimpleGrid>
        {crew.length === 0 ? <Text fz="sm" c="dimmed">{t('qual.crewHours.noCrew')}</Text> : (
          <Checkbox.Group label={t('qual.crewHours.people')} description={t('qual.crewHours.ownHint')} error={form.errors.rows} value={form.values.rows} onChange={(x) => form.setFieldValue('rows', x)}>
            <Stack gap={6} mt={6}>{crew.map((p) => (
              <Group key={p.id} justify="space-between" wrap="nowrap" align="flex-start">
                <Checkbox value={p.id} label={p.name} mt={4} />
                {form.values.rows.includes(p.id) && <Group gap={6} wrap="nowrap">{ownInput(p.id, p.name, 'hours')}{ownInput(p.id, p.name, 'overtimeHours')}</Group>}
              </Group>
            ))}</Stack>
          </Checkbox.Group>
        )}
        <Textarea label={t('qual.crewHours.notes')} autosize {...form.getInputProps('notes')} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button type="submit" loading={form.submitting} disabled={form.values.rows.length === 0}>{t('qual.crewHours.log')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
