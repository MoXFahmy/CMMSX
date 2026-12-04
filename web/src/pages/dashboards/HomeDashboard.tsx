import { Anchor, Group, Stack, Title } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DashboardBoard } from './DashboardBoard';
import { getDashboard } from './dashboards';

/**
 * The home page's "dashboard" card (0.36.0): the dashboard's widgets in place, full width, under a header that opens the dashboard page. If the
 * dashboard can't be read (deleted, or no longer shared) the card shows nothing, quietly.
 */
export function HomeDashboard({ id }: { id: string }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['dashboard-board', id], queryFn: () => getDashboard(id), retry: false });
  if (!data) return null;
  return (
    <Stack gap="sm">
      <Group justify="space-between" wrap="nowrap" gap="sm">
        <Title order={2} fz={16} fw={600} lh="22px" style={{ minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{data.name}</Title>
        <Anchor component={Link} to={`/dashboards/${id}`} fz="sm" style={{ whiteSpace: 'nowrap' }}>{t('dashboards.openDashboard')}</Anchor>
      </Group>
      <DashboardBoard widgets={data.widgets} />
    </Stack>
  );
}
