import { useState } from 'react';
import { ActionIcon, Badge, Button, Card, Center, Group, Loader, Modal, SimpleGrid, Stack, Text, TextInput, Title, Tooltip } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconLayoutDashboard, IconPlus, IconTrash } from '@tabler/icons-react';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmDelete } from '@/components/confirm';
import { PageHeader } from '@/components/PageHeader';
import { helpFirst } from '@/help/shell/anchor';
import { notifyError, notifySuccess } from '@/components/utils';
import { createDashboard, deleteDashboard, listDashboards, MAX_NAME, type DashboardSummary } from './dashboards';

/** Dashboards (0.36.0): the person's own, and the ones shared with them. */
export function DashboardsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const { data, isLoading } = useQuery({ queryKey: ['dashboards'], queryFn: listDashboards });
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState('');
  const create = useMutation({
    mutationFn: () => createDashboard({ name: name.trim(), widgets: [], sharedRoleIds: [] }),
    onSuccess: async (r) => { await qc.invalidateQueries({ queryKey: ['dashboards'] }); setCreating(false); setName(''); navigate(`/dashboards/${r.id}?edit=1`); },
    onError: notifyError,
  });
  const remove = useMutation({
    mutationFn: (d: DashboardSummary) => deleteDashboard(d.id),
    onSuccess: async () => { await qc.invalidateQueries({ queryKey: ['dashboards'] }); notifySuccess(t('dashboards.deleted')); },
    onError: notifyError,
  });
  const mine = (data ?? []).filter((d) => d.mine);
  const shared = (data ?? []).filter((d) => !d.mine);
  const ordered = [...mine, ...shared]; // the two sections, top to bottom: only the very first card carries the help anchor

  const section = (title: string, list: DashboardSummary[], empty: string) => (
    <Stack gap="sm">
      <Title order={4}>{title}</Title>
      {list.length === 0 ? <Text c="dimmed" fz="sm">{empty}</Text> : (
        <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }}>
          {list.map((d) => (
            <Card key={d.id} {...helpFirst(ordered.indexOf(d), 'dash.list.first')} component={Link} to={`/dashboards/${d.id}`} className="hover-card" padding="lg">
              <Group justify="space-between" wrap="nowrap" align="flex-start">
                <Stack gap={2} style={{ minWidth: 0 }}>
                  <Text fw={600} lineClamp={2}>{d.name}</Text>
                  <Text fz="sm" c="dimmed">{t('dashboards.widgetsCount', { count: d.widgetCount })}</Text>
                </Stack>
                {d.canDelete && (
                  <Tooltip label={t('common.delete')}>
                    <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')}
                      onClick={(e) => { e.preventDefault(); e.stopPropagation(); confirmDelete(d.name, () => remove.mutateAsync(d)); }}><IconTrash size={16} /></ActionIcon>
                  </Tooltip>
                )}
              </Group>
              <Group gap={6} mt="xs">
                {d.sharedRoleIds.length > 0 && <Badge size="sm" variant="light">{t('rep.saved.shared')}</Badge>}
                {!d.mine && d.ownerName && <Text fz="xs" c="dimmed">{t('rep.saved.by', { name: d.ownerName })}</Text>}
              </Group>
            </Card>
          ))}
        </SimpleGrid>
      )}
    </Stack>
  );

  return (
    <>
      <PageHeader title={t('dashboards.title')} subtitle={t('dashboards.subtitle')}
        actions={can(P.dashboardsManage) && <Button data-help="dash.list.new" leftSection={<IconPlus size={16} />} onClick={() => setCreating(true)}>{t('dashboards.new')}</Button>} />
      {isLoading ? <Center h={200}><Loader /></Center> : (
        <Stack gap="xl">
          {section(t('dashboards.mine'), mine, t('dashboards.noneMine'))}
          {section(t('dashboards.shared'), shared, t('dashboards.noneShared'))}
        </Stack>
      )}
      <Modal opened={creating} onClose={() => setCreating(false)} title={t('dashboards.new')}>
        <form onSubmit={(e) => { e.preventDefault(); if (name.trim()) create.mutate(); }}>
          <Stack>
            <TextInput data-help="dash.form.name" label={t('dashboards.name')} required maxLength={MAX_NAME} data-autofocus value={name} onChange={(e) => setName(e.currentTarget.value)} leftSection={<IconLayoutDashboard size={16} />} />
            <Group justify="flex-end">
              <Button variant="default" onClick={() => setCreating(false)}>{t('common.cancel')}</Button>
              <Button data-help="dash.form.save" type="submit" loading={create.isPending} disabled={!name.trim()}>{t('common.create')}</Button>
            </Group>
          </Stack>
        </form>
      </Modal>
    </>
  );
}
