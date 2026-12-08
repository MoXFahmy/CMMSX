import { useEffect, useState } from 'react';
import { Button, Group, Modal, MultiSelect, NumberInput, SegmentedControl, Select, Stack, Switch, Text } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { notifyError, notifySuccess } from '@/components/utils';
import {
  createSchedule, describe, emptySchedule, FREQUENCIES, hourText, keepKnown, LAST_DAY_OF_MONTH, MAX_RECIPIENTS, recipientOptions, scheduleProblem, schedulePeople,
  toInput, updateSchedule, WEEKDAYS, type Frequency, type Schedule, type ScheduleInput, type Weekday,
} from './schedule';

/** What a new schedule sends: a saved report or a dashboard. */
export type ScheduleTarget = { savedReportId?: string; dashboardId?: string; name: string };

const HOURS = Array.from({ length: 24 }, (_, h) => ({ value: String(h), label: hourText(h) }));

/**
 * "Send by e-mail…" (0.36.0): how often, the day, the hour (in the organization's time zone) and the people, for a new schedule of a saved report
 * or a dashboard, or to change one of the person's own. The server refuses people who can't see what is sent, and names them.
 */
export function ScheduleDialog({ opened, onClose, target, schedule }:
  { opened: boolean; onClose: () => void; target?: ScheduleTarget; schedule?: Schedule }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [draft, setDraft] = useState<ScheduleInput>(emptySchedule);
  const [tried, setTried] = useState(false);
  const { data: people } = useQuery({ queryKey: ['report-schedule-people'], queryFn: schedulePeople, enabled: opened });

  // Each opening starts from the schedule being changed, or a new one for the target.
  useEffect(() => {
    if (!opened) return;
    setTried(false);
    setDraft(schedule ? toInput(schedule) : { ...emptySchedule(), savedReportId: target?.savedReportId ?? null, dashboardId: target?.dashboardId ?? null });
  }, [opened, schedule, target?.savedReportId, target?.dashboardId]);

  // Someone chosen before who no longer has an account drops out, so the server isn't sent a person it would refuse.
  useEffect(() => {
    if (people) setDraft((d) => ({ ...d, recipientUserIds: keepKnown(d.recipientUserIds, people) }));
  }, [people]);

  const save = useMutation({
    mutationFn: () => (schedule ? updateSchedule(schedule.id, draft) : createSchedule(draft)),
    onSuccess: async () => { await qc.invalidateQueries({ queryKey: ['report-schedules'] }); notifySuccess(t('rep.schedule.saved')); onClose(); },
    onError: notifyError,
  });
  const problem = scheduleProblem(draft);
  const set = (patch: Partial<ScheduleInput>) => setDraft((d) => ({ ...d, ...patch }));
  const name = schedule?.targetName ?? target?.name ?? '';

  return (
    <Modal opened={opened} onClose={onClose} title={t('rep.schedule.dialogTitle', { name })} size="lg">
      <form onSubmit={(e) => { e.preventDefault(); setTried(true); if (!problem) save.mutate(); }}>
        <Stack>
          <Stack gap={4}>
            <Text fz="sm" fw={500}>{t('rep.schedule.frequency')}</Text>
            <SegmentedControl value={draft.frequency} onChange={(v) => set({ frequency: v as Frequency })}
              data={FREQUENCIES.map((f) => ({ value: f, label: t(`rep.schedule.${f.toLowerCase()}`) }))} />
          </Stack>
          <Group grow align="flex-start">
            {draft.frequency === 'Weekly' && (
              <Select data-help="rep.schedule.day" label={t('rep.schedule.day')} data={WEEKDAYS.map((d) => ({ value: d, label: t(`pm.days.${d}`) }))} value={draft.dayOfWeek}
                onChange={(v) => set({ dayOfWeek: (v as Weekday | null) ?? null })} allowDeselect={false} />
            )}
            {draft.frequency === 'Monthly' && (
              <NumberInput label={t('rep.schedule.dayOfMonth')} description={t('rep.schedule.dayOfMonthHint')} min={1} max={LAST_DAY_OF_MONTH} allowDecimal={false}
                value={draft.dayOfMonth ?? ''} onChange={(v) => set({ dayOfMonth: typeof v === 'number' ? v : null })} />
            )}
            <Select data-help="rep.schedule.hour" label={t('rep.schedule.hour')} description={t('rep.schedule.zoneHint')} data={HOURS} value={String(draft.hour)}
              onChange={(v) => set({ hour: v === null ? draft.hour : Number(v) })} allowDeselect={false} />
          </Group>
          <MultiSelect data-help="rep.schedule.recipients" label={t('rep.schedule.recipients')} description={t('rep.schedule.recipientsHint')} data={recipientOptions(people ?? [])}
            value={draft.recipientUserIds} onChange={(ids) => set({ recipientUserIds: ids })} searchable clearable maxValues={MAX_RECIPIENTS} />
          <Switch label={t('rep.schedule.active')} checked={draft.active} onChange={(e) => set({ active: e.currentTarget.checked })} />
          <Text fz="sm" c="dimmed">{describe(draft, t)}</Text>
          {tried && problem && <Text fz="sm" c="red">{t(problem, { max: MAX_RECIPIENTS })}</Text>}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
            <Button data-help="rep.schedule.save" type="submit" loading={save.isPending}>{t('common.save')}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
