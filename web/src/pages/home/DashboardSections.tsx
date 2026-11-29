import type { ReactNode } from 'react';
import { Box, Button, Card, Grid, Group, Loader, SimpleGrid, Stack, Table, Text, ThemeIcon, Title, Center, Anchor } from '@mantine/core';
import { DonutChart, BarChart } from '@mantine/charts';
import { useChartAxes } from '@/components/chartDirection';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import dayjs from 'dayjs';
import { useTranslation } from 'react-i18next';
import { IconAlertOctagon, IconAlertTriangle, IconBox, IconCash, IconShieldCheck, IconTool, IconDatabaseImport, IconClipboardList, IconClockExclamation, IconCircleCheck, IconInbox, IconHourglass, IconBellRinging } from '@tabler/icons-react';
import { PriorityBadge, WoStatusBadge } from '@/components/WorkBadges';
import { get, post } from '@/api/client';
import type { Dashboard } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { StatusBadge, statusColors } from '@/components/Badges';
import { PageHeader } from '@/components/PageHeader';
import { fmtDate, fmtMoney, fromNow, notifyError, notifySuccess } from '@/components/utils';
import { CodeText } from '@/components/CodeText';

export function Kpi({ label, value, icon: Icon, color, to }: { label: string; value: string; icon: typeof IconBox; color: string; to?: string }) {
  const inner = (
    <Group justify="space-between" wrap="nowrap">
      <Stack gap={2}>
        <Text c="dimmed" fz="xs" tt="uppercase" fw={700}>{label}</Text>
        <Text fz={28} fw={700} lh={1.1}>{value}</Text>
      </Stack>
      <ThemeIcon size={44} radius="md" variant="light" color={color}><Icon size={24} /></ThemeIcon>
    </Group>
  );
  return to ? <Card component={Link} to={to} className="kpi-card">{inner}</Card> : <Card className="kpi-card">{inner}</Card>;
}

/** The dashboard's numbers, fetched once for every section on the page. */
export function useDashboard(enabled = true) {
  const { can } = useAuth();
  return useQuery({ queryKey: ['dashboard'], queryFn: () => get<Dashboard>('/dashboard'), enabled: enabled && can(P.dashboardView) });
}

/** The "completed in 30 days" counts open the list of work completed since then: the server's date (the organization's time zone), not this browser's clock. */
const since30 = (data: Dashboard) => data.work.completedFrom ?? dayjs().subtract(30, 'day').format('YYYY-MM-DD');

export function WorkSummary({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, lg: 3 }}>
      <Kpi label={t('dashboard.openWork')} value={data.work.open.toLocaleString()} icon={IconClipboardList} color="blue" to="/work-orders" />
      <Kpi label={t('dashboard.lateWork')} value={(data.work.late ?? data.work.overdue).toLocaleString()} icon={IconClockExclamation} color="red" to="/work-orders?view=overdue" />
      <Kpi label={t('dashboard.dueSoon')} value={(data.work.dueSoon ?? 0).toLocaleString()} icon={IconHourglass} color="orange" to="/work-orders?view=dueSoon" />
      <Kpi label={t('dashboard.responseLate')} value={(data.work.responseLate ?? 0).toLocaleString()} icon={IconBellRinging} color="red" to="/work-orders?view=responseLate" />
      <Kpi label={t('dashboard.completed30')} value={data.work.completedLast30.toLocaleString()} icon={IconCircleCheck} color="teal" to={`/work-orders?tab=all&completedFrom=${since30(data)}`} />
      <Kpi label={t('dashboard.requestsAwaiting')} value={data.work.requestsAwaiting.toLocaleString()} icon={IconInbox} color="grape" to="/work-requests" />
    </SimpleGrid>
  );
}

export function WorkBySite({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  if ((data.bySiteWork?.length ?? 0) === 0) return null;
  const since = since30(data);
  return (
    <Card p={0}>
      <Title order={5} p="md" pb="xs">{t('dashboard.workBySite', { site: terms.site.toLowerCase() })}</Title>
      <Table.ScrollContainer minWidth={520}>
        <Table verticalSpacing={6} highlightOnHover>
          <Table.Thead><Table.Tr>
            <Table.Th>{terms.site}</Table.Th>
            <Table.Th ta="end">{t('dashboard.openWork')}</Table.Th>
            <Table.Th ta="end">{t('dashboard.lateWork')}</Table.Th>
            <Table.Th ta="end">{t('dashboard.completed30')}</Table.Th>
            <Table.Th ta="end">{t('dashboard.requestsAwaiting')}</Table.Th>
          </Table.Tr></Table.Thead>
          <Table.Tbody>
            {data.bySiteWork!.map((s) => (
              <Table.Tr key={s.siteId}>
                <Table.Td><Text fz="sm" fw={500}>{s.name}</Text></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-orders?siteId=${s.siteId}`} fz="sm" fw={600}>{s.open.toLocaleString()}</Anchor></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-orders?view=overdue&siteId=${s.siteId}`} fz="sm" fw={600} c={s.late ? 'red' : undefined}>{s.late.toLocaleString()}</Anchor></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-orders?tab=all&completedFrom=${since}&siteId=${s.siteId}`} fz="sm">{s.completedLast30.toLocaleString()}</Anchor></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-requests?siteId=${s.siteId}`} fz="sm">{s.requestsWaiting.toLocaleString()}</Anchor></Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

export function UrgentWork({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  if (data.work.urgent.length === 0) return null;
  return (
    <Card>
      <Title order={5} mb="sm">{t('dashboard.urgentWork')}</Title>
      <Table verticalSpacing={6}><Table.Tbody>
        {data.work.urgent.map((w) => (
          <Table.Tr key={w.id}>
            <Table.Td w={110}><Anchor component={Link} to={`/work-orders/${w.id}`} fz="sm" fw={600}><CodeText>{w.number}</CodeText></Anchor></Table.Td>
            <Table.Td><Text fz="sm" lineClamp={1}>{w.title}</Text></Table.Td>
            <Table.Td visibleFrom="sm"><Text fz="sm" c="dimmed">{w.assetNumber}</Text></Table.Td>
            <Table.Td w={110}><PriorityBadge value={w.priority} /></Table.Td>
            <Table.Td w={120}><WoStatusBadge status={w.status} /></Table.Td>
            <Table.Td w={110} visibleFrom="sm"><Text fz="sm" c="dimmed">{fmtDate(w.dueDate)}</Text></Table.Td>
          </Table.Tr>
        ))}
      </Table.Tbody></Table>
    </Card>
  );
}

export function AssetSummary({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const { me, can } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, lg: can(P.assetsView) ? 5 : 4 }}>
      <Kpi label={t('dashboard.totalAssets')} value={data.totals.assets.toLocaleString()} icon={IconBox} color="brand" to="/assets" />
      {can(P.assetsView) && <Kpi label={t('dashboard.assetsDown')} value={(data.totals.assetsDown ?? 0).toLocaleString()} icon={IconAlertOctagon} color="red" to="/assets?downNow=true" />}
      <Kpi label={t('dashboard.critical')} value={data.totals.criticalAssets.toLocaleString()} icon={IconAlertTriangle} color="red" to="/assets?criticality=Critical" />
      <Kpi label={t('dashboard.underRepair')} value={data.totals.underRepair.toLocaleString()} icon={IconTool} color="orange" to="/assets?status=UnderRepair" />
      <Kpi label={t('dashboard.assetValue')} value={fmtMoney(data.totals.assetValue, currency)} icon={IconCash} color="teal" />
    </SimpleGrid>
  );
}

export function AssetsByStatus({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Card h="100%">
      <Title order={5} mb="md">{t('dashboard.byStatus')}</Title>
      <Group justify="center" wrap="nowrap" align="center">
        <DonutChart size={170} thickness={26} withTooltip data={data.byStatus.map((s) => ({ name: t(`status.${s.status}`), value: s.count, color: `${statusColors[s.status]}.6` }))} />
        <Stack gap={6}>
          {data.byStatus.map((s) => (
            <Anchor key={s.status} component={Link} to={`/assets?status=${s.status}`} underline="never" c="inherit">
              <Group gap={8} wrap="nowrap"><StatusBadge status={s.status} /><Text fw={600}>{s.count}</Text></Group>
            </Anchor>
          ))}
        </Stack>
      </Group>
    </Card>
  );
}

export function AssetsByCategory({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const axes = useChartAxes({ yAxisProps: { width: 170, interval: 0 } });
  return (
    <Card h="100%">
      <Title order={5} mb="md">{t('dashboard.byCategory')}</Title>
      <BarChart h={Math.max(160, data.byCategory.length * 30 + 40)} data={data.byCategory.map((c) => ({ name: c.name, count: c.count }))} dataKey="name" orientation="vertical" {...axes}
        series={[{ name: 'count', label: terms.assets, color: 'brand.6' }]} gridAxis="none" />
    </Card>
  );
}

export function AssetsBySite({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Card h="100%">
      <Title order={5} mb="sm">{t('dashboard.bySite')}</Title>
      <Table verticalSpacing={6}>
        <Table.Tbody>
          {data.bySite.map((s) => (
            <Table.Tr key={s.siteId}><Table.Td><Anchor component={Link} to={`/assets?siteId=${s.siteId}`} fz="sm">{s.name}</Anchor></Table.Td><Table.Td ta="end" fw={600}>{s.count}</Table.Td></Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Card>
  );
}

export function WarrantySoon({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Card h="100%">
      <Group justify="space-between" mb="sm"><Title order={5}>{t('dashboard.upcomingWarranty')}</Title><ThemeIcon variant="light" color="yellow"><IconShieldCheck size={16} /></ThemeIcon></Group>
      {data.warrantyExpiring.length === 0 ? <Text c="dimmed" fz="sm">{t('common.noRecords')}</Text> : (
        <Stack gap={8}>
          {data.warrantyExpiring.map((a) => (
            <Group key={a.id} justify="space-between" wrap="nowrap">
              <Anchor component={Link} to={`/assets/${a.id}`} fz="sm" lineClamp={1}>{a.assetNumber} · {a.name}</Anchor>
              <Text fz="xs" c="dimmed" style={{ whiteSpace: 'nowrap' }}>{fmtDate(a.warrantyExpiresOn)}</Text>
            </Group>
          ))}
        </Stack>
      )}
    </Card>
  );
}

export function RecentAssets({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Card h="100%">
      <Title order={5} mb="sm">{t('dashboard.recentAssets')}</Title>
      <Stack gap={8}>
        {data.recentAssets.map((a) => (
          <Group key={a.id} justify="space-between" wrap="nowrap">
            <Stack gap={0} style={{ minWidth: 0 }}>
              <Anchor component={Link} to={`/assets/${a.id}`} fz="sm" lineClamp={1}>{a.assetNumber} · {a.name}</Anchor>
              <Text fz="xs" c="dimmed" lineClamp={1}>{a.siteName} · {fromNow(a.createdAt)}</Text>
            </Stack>
            <div style={{ flexShrink: 0 }}><StatusBadge status={a.status} /></div>
          </Group>
        ))}
      </Stack>
    </Card>
  );
}

/** The greeting at the top of the home page. */
export function useGreeting() {
  const { t } = useTranslation();
  const { me } = useAuth();
  return t('dashboard.greeting', { name: me?.user.fullName.split(' ')[0] ?? '' });
}

/**
 * Today's dashboard, exactly as before 0.22.0: for people whose roles have no home page. `top` (the person's counters)
 * goes under the greeting.
 */
export function ClassicDashboard({ top }: { top?: ReactNode }) {
  const { t } = useTranslation();
  const { terms, can } = useAuth();
  const qc = useQueryClient();
  const { data, isLoading } = useDashboard();
  const greeting = useGreeting();
  const sample = useMutation({
    mutationFn: () => post<{ created: number }>('/settings/sample-data'),
    onSuccess: (r) => { notifySuccess(t('dashboard.sampleLoaded', { count: r.created })); void qc.invalidateQueries(); },
    onError: notifyError,
  });

  if (isLoading || !data) return <Center h={300}><Loader /></Center>;

  if (data.totals.assets === 0 && data.totals.sites === 0) {
    return (
      <>
        <PageHeader title={greeting} />
        {top}
        <Card p="xl" maw={720}>
          <Stack align="flex-start">
            <ThemeIcon size={48} radius="md" variant="light"><IconDatabaseImport size={26} /></ThemeIcon>
            <Title order={3}>{t('dashboard.emptyTitle')}</Title>
            <Text c="dimmed">{t('dashboard.emptyBody')}</Text>
            <Group>
              {can(P.locationsManage) && <Button component={Link} to="/locations">{t('locations.newSite')}</Button>}
              {can(P.settingsManage) && <Button variant="light" loading={sample.isPending} onClick={() => sample.mutate()}>{t('dashboard.loadSample')}</Button>}
            </Group>
          </Stack>
        </Card>
      </>
    );
  }

  return (
    <>
      <PageHeader title={greeting} subtitle={t('dashboard.subtitle', { sites: terms.sites.toLowerCase() })} />
      {top}
      {can(P.woView) && (
        <>
          <Box mb="lg"><WorkSummary data={data} /></Box>
          {(data.bySiteWork?.length ?? 0) > 0 && <Box mb="lg"><WorkBySite data={data} /></Box>}
          {data.work.urgent.length > 0 && <Box mb="lg"><UrgentWork data={data} /></Box>}
        </>
      )}
      <Box mb="lg"><AssetSummary data={data} /></Box>
      <Grid mb="lg">
        <Grid.Col span={{ base: 12, md: 5 }}><AssetsByStatus data={data} /></Grid.Col>
        <Grid.Col span={{ base: 12, md: 7 }}><AssetsByCategory data={data} /></Grid.Col>
      </Grid>
      <Grid>
        <Grid.Col span={{ base: 12, md: 4 }}><AssetsBySite data={data} /></Grid.Col>
        <Grid.Col span={{ base: 12, md: 4 }}><WarrantySoon data={data} /></Grid.Col>
        <Grid.Col span={{ base: 12, md: 4 }}><RecentAssets data={data} /></Grid.Col>
      </Grid>
    </>
  );
}
