import { useState } from 'react';
import { ActionIcon, Alert, Badge, Card, Center, Group, Loader, Stack, Table, Text, Tooltip } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconMailForward, IconPencil, IconPlayerPause, IconPlayerPlay, IconTrash } from '@tabler/icons-react';
import { confirmDelete } from '@/components/confirm';
import { PageHeader } from '@/components/PageHeader';
import { notifyError, notifySuccess } from '@/components/utils';
import { ScheduleDialog } from './ScheduleDialog';
import { deleteSchedule, describe, listSchedules, runText, sendScheduleNow, toInput, updateSchedule, type Schedule } from './schedule';
import { helpFirst } from '@/help/shell/anchor';

/**
 * Scheduled e-mails (0.36.0), linked from the reports page: a dashboard manager's own schedules, or every schedule for a settings manager, who may
 * pause or delete someone else's but not change it. The owner changes theirs here and can send themselves a copy now.
 */
export function SchedulesPage() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const { data, isLoading, error } = useQuery({ queryKey: ['report-schedules'], queryFn: listSchedules });
  const [editing, setEditing] = useState<Schedule | null>(null);
  const refresh = () => qc.invalidateQueries({ queryKey: ['report-schedules'] });
  const toggle = useMutation({
    mutationFn: (s: Schedule) => updateSchedule(s.id, { ...toInput(s), active: !s.active }),
    onSuccess: refresh,
    onError: notifyError,
  });
  const remove = useMutation({
    mutationFn: (s: Schedule) => deleteSchedule(s.id),
    onSuccess: async () => { await refresh(); notifySuccess(t('rep.schedule.deleted')); },
    onError: notifyError,
  });
  const sendNow = useMutation({
    mutationFn: (s: Schedule) => sendScheduleNow(s.id),
    onSuccess: () => notifySuccess(t('rep.schedule.sent')),
    onError: notifyError,
  });
  const locale = i18n.language === 'ar' ? 'ar-EG' : 'en-GB';
  const what = (s: Schedule) => s.targetName ?? '…';
  // The send-now button shows only on the person's own schedules, so the anchor goes on the first of those.
  const firstMine = (data ?? []).findIndex((s) => s.mine);

  return (
    <>
      <PageHeader crumbs={[{ label: t('rep.title'), to: '/reports' }, { label: t('rep.schedule.title') }]} title={t('rep.schedule.title')} subtitle={t('rep.schedule.subtitle')} />
      {isLoading && <Center h={200}><Loader /></Center>}
      {error && <Alert color="red">{(error as Error).message}</Alert>}
      {data && data.length === 0 && <Alert color="gray" variant="light">{t('rep.schedule.none')}</Alert>}
      {data && data.length > 0 && (
        <Card padding={0}>
          <Table.ScrollContainer minWidth={940}>
            <Table verticalSpacing="sm" highlightOnHover>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>{t('rep.schedule.what')}</Table.Th>
                  <Table.Th>{t('rep.schedule.when')}</Table.Th>
                  <Table.Th>{t('rep.schedule.to')}</Table.Th>
                  <Table.Th>{t('rep.schedule.next')}</Table.Th>
                  <Table.Th>{t('rep.schedule.lastRun')}</Table.Th>
                  <Table.Th>{t('rep.schedule.last')}</Table.Th>
                  <Table.Th />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {data.map((s, i) => (
                  <Table.Tr key={s.id} {...helpFirst(i, 'rep.schedules.first')}>
                    <Table.Td>
                      <Stack gap={2}>
                        {s.dashboardId ? <Text fw={500} component={Link} to={`/dashboards/${s.dashboardId}`}>{what(s)}</Text> : <Text fw={500}>{what(s)}</Text>}
                        <Text fz="xs" c="dimmed">
                          {[s.dashboardId ? t('rep.schedule.dashboard') : t('rep.schedule.report'), !s.mine && s.ownerName ? t('rep.schedule.by', { name: s.ownerName }) : null]
                            .filter(Boolean).join(' · ')}
                        </Text>
                      </Stack>
                    </Table.Td>
                    <Table.Td><Text fz="sm">{describe(s, t)}</Text></Table.Td>
                    <Table.Td><Text fz="sm" lineClamp={2}>{s.recipients.map((p) => p.name).join(', ')}</Text></Table.Td>
                    <Table.Td>
                      {s.active ? <Text fz="sm">{runText(s.nextRunAt, s.timeZone, locale)}</Text> : <Badge variant="light" color="gray">{t('rep.schedule.paused')}</Badge>}
                    </Table.Td>
                    <Table.Td><Text fz="sm">{runText(s.lastRunAt, s.timeZone, locale)}</Text></Table.Td>
                    <Table.Td><Text fz="sm" c="dimmed">{s.lastResult ?? '—'}</Text></Table.Td>
                    <Table.Td>
                      <Group gap={4} justify="flex-end" wrap="nowrap">
                        {s.mine && (
                          <Tooltip label={t('rep.schedule.sendNow')}>
                            <ActionIcon {...helpFirst(i === firstMine ? 0 : 1, 'rep.schedules.send-now')} variant="subtle" aria-label={t('rep.schedule.sendNow')} loading={sendNow.isPending && sendNow.variables?.id === s.id}
                              onClick={() => sendNow.mutate(s)}><IconMailForward size={16} /></ActionIcon>
                          </Tooltip>
                        )}
                        {s.mine && (
                          <Tooltip label={t('common.edit')}>
                            <ActionIcon variant="subtle" aria-label={t('common.edit')} onClick={() => setEditing(s)}><IconPencil size={16} /></ActionIcon>
                          </Tooltip>
                        )}
                        <Tooltip label={s.active ? t('rep.schedule.pause') : t('rep.schedule.resume')}>
                          <ActionIcon variant="subtle" aria-label={s.active ? t('rep.schedule.pause') : t('rep.schedule.resume')}
                            loading={toggle.isPending && toggle.variables?.id === s.id} onClick={() => toggle.mutate(s)}>
                            {s.active ? <IconPlayerPause size={16} /> : <IconPlayerPlay size={16} />}
                          </ActionIcon>
                        </Tooltip>
                        <Tooltip label={t('common.delete')}>
                          <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')}
                            onClick={() => confirmDelete(what(s), () => remove.mutateAsync(s))}><IconTrash size={16} /></ActionIcon>
                        </Tooltip>
                      </Group>
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        </Card>
      )}
      <ScheduleDialog opened={editing !== null} onClose={() => setEditing(null)} schedule={editing ?? undefined} />
    </>
  );
}
