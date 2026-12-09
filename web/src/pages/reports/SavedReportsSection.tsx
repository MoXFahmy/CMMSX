import { useState } from 'react';
import { ActionIcon, Badge, Card, Group, SimpleGrid, Stack, Text, Title, Tooltip } from '@mantine/core';
import { IconDeviceFloppy, IconMailForward, IconTrash } from '@tabler/icons-react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmDelete } from '@/components/confirm';
import { notifyError, notifySuccess } from '@/components/utils';
import { deleteSavedReport, listSavedReports, presetLabel, savedLink, type SavedReport } from './savedReports';
import { helpFirst } from '@/help/shell/anchor';
import { ScheduleDialog, type ScheduleTarget } from './ScheduleDialog';

/** The "Saved" section on top of the reports page (0.36.0): the reports saved by the person or shared with them; opening one fills the report with its choices. */
export function SavedReportsSection({ filter }: { filter: string }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['saved-reports'], queryFn: listSavedReports });
  const [scheduling, setScheduling] = useState<ScheduleTarget | null>(null);
  const remove = useMutation({
    mutationFn: (s: SavedReport) => deleteSavedReport(s.id),
    onSuccess: async () => { await qc.invalidateQueries({ queryKey: ['saved-reports'] }); notifySuccess(t('rep.saved.removed')); },
    onError: notifyError,
  });
  const list = (data ?? []).filter((s) => !filter || `${s.name} ${s.reportTitle}`.toLowerCase().includes(filter.toLowerCase()));
  if (list.length === 0) return null;
  const period = (s: SavedReport) => s.choices.preset ? presetLabel(s.choices.preset, t) : s.choices.from && s.choices.to ? `${s.choices.from} – ${s.choices.to}` : null;
  return (
    <div>
      <Group gap="xs" mb="sm"><IconDeviceFloppy size={18} /><Title order={4}>{t('rep.saved.title')}</Title></Group>
      <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }}>
        {list.map((s, i) => (
          <Card key={s.id} component={Link} to={savedLink(s)} className="hover-card" padding="lg">
            <Group justify="space-between" wrap="nowrap" align="flex-start">
              <Stack gap={2} style={{ minWidth: 0 }}>
                <Text fw={600}>{s.name}</Text>
                <Text fz="sm" c="dimmed">{[s.reportTitle, period(s)].filter(Boolean).join(' · ')}</Text>
              </Stack>
              <Group gap={2} wrap="nowrap">
                {can(P.dashboardsManage) && (
                  <Tooltip label={t('rep.schedule.sendByEmail')}>
                    <ActionIcon {...helpFirst(i, 'rep.run.schedule')} variant="subtle" aria-label={t('rep.schedule.sendByEmail')}
                      onClick={(e) => { e.preventDefault(); e.stopPropagation(); setScheduling({ savedReportId: s.id, name: s.name }); }}><IconMailForward size={16} /></ActionIcon>
                  </Tooltip>
                )}
                {s.canEdit && (
                  <Tooltip label={t('common.delete')}>
                    <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')}
                      onClick={(e) => { e.preventDefault(); e.stopPropagation(); confirmDelete(s.name, () => remove.mutateAsync(s)); }}><IconTrash size={16} /></ActionIcon>
                  </Tooltip>
                )}
              </Group>
            </Group>
            <Group gap={6} mt="xs">
              {s.sharedRoleIds.length > 0 && <Badge size="sm" variant="light">{t('rep.saved.shared')}</Badge>}
              {!s.mine && s.ownerName && <Text fz="xs" c="dimmed">{t('rep.saved.by', { name: s.ownerName })}</Text>}
            </Group>
          </Card>
        ))}
      </SimpleGrid>
      <ScheduleDialog opened={scheduling !== null} onClose={() => setScheduling(null)} target={scheduling ?? undefined} />
    </div>
  );
}
