import type { ReactNode } from 'react';
import { Box, Button, Card, Grid, Group, Loader, SimpleGrid, Stack, Table, Text, ThemeIcon, Title, Center, Anchor } from '@mantine/core';
import { DonutChart, BarChart } from '@mantine/charts';
import { useChartAxes } from '@/components/chartDirection';
import { assetStatusChartColor, chartSeries, chartTheme, kpiValueSize } from '@/components/chartColors';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import dayjs from 'dayjs';
import { useTranslation } from 'react-i18next';
import { IconAlertOctagon, IconAlertTriangle, IconAlertTriangleFilled, IconBox, IconCash, IconShieldCheck, IconTool, IconDatabaseImport } from '@tabler/icons-react';
import { PriorityBadge } from '@/components/WorkBadges';
import { get, post } from '@/api/client';
import type { Dashboard } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { StatusBadge } from '@/components/Badges';
import { PageHeader } from '@/components/PageHeader';
import { fmtDate, fmtMoney, fromNow, notifyError, notifySuccess } from '@/components/utils';
import { CodeText } from '@/components/CodeText';
import { StatusChip } from '@/components/StatusChip';
import { attentionItems } from './attention';

/** A Control Room panel: a titled header strip (title, optional note or link at the end) over its content. `flush` drops the content padding (tables). */
export function Panel({ title, aside, flush, children, h100 = true }: { title: ReactNode; aside?: ReactNode; flush?: boolean; children: ReactNode; h100?: boolean }) {
  return (
    <Card p={0} h={h100 ? '100%' : undefined}>
      <Group justify="space-between" wrap="nowrap" gap="sm" px="md" py={12} style={{ borderBlockEnd: '1px solid var(--cmx-line-row)' }}>
        <Title order={2} fz={16} fw={600} lh="22px" style={{ minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{title}</Title>
        {aside && <Text component="div" fz="sm" c="var(--cmx-label)" style={{ flexShrink: 0 }}>{aside}</Text>}
      </Group>
      <Box p={flush ? 0 : 'md'}>{children}</Box>
    </Card>
  );
}

/** A count tile: caption, a large number and an optional icon. The tile opens `to`. */
export function Kpi({ label, value, icon: Icon, color, to }: { label: string; value: string; icon: typeof IconBox; color: string; to?: string }) {
  const inner = (
    <Group justify="space-between" wrap="nowrap" align="flex-start">
      <Stack gap={4} style={{ minWidth: 0 }}>
        <Text className="cmx-label" lineClamp={1}>{label}</Text>
        <Text fz={kpiValueSize(value, 30)} fw={600} lh="36px" style={{ whiteSpace: 'nowrap' }}>{value}</Text>
      </Stack>
      <ThemeIcon size={32} radius={4} variant="light" color={color}><Icon size={18} aria-hidden /></ThemeIcon>
    </Group>
  );
  return to ? <Card component={Link} to={to} className="kpi-card" p="md">{inner}</Card> : <Card className="kpi-card" p="md">{inner}</Card>;
}

/**
 * A work tile: the caption and large number open the list; the optional sub-line is its own link to a narrower list
 * (stopped colour with an icon when `alert`). The tile is one click target, with the sub-line sitting above it.
 */
function WorkTile({ label, value, to, sub }: { label: string; value: number; to: string; sub?: { text: string; to: string; alert?: boolean } }) {
  return (
    <Card p="md" className="kpi-card cmx-tile" style={{ position: 'relative' }}>
      <Stack gap={4}>
        <Anchor component={Link} to={to} underline="never" c="inherit" className="cmx-tile-link">
          <Text className="cmx-label" lineClamp={1}>{label}</Text>
          <Text fz={kpiValueSize(value.toLocaleString(), 32)} fw={600} lh="38px" style={{ whiteSpace: 'nowrap' }}>{value.toLocaleString()}</Text>
        </Anchor>
        {sub && (
          <Anchor component={Link} to={sub.to} underline="hover" fz={13} fw={600} style={{ position: 'relative', zIndex: 1, alignSelf: 'flex-start', display: 'inline-flex', alignItems: 'center', gap: 4, color: sub.alert ? 'var(--cmx-stopped-fg)' : 'var(--cmx-label)' }}>
            {sub.alert && <IconAlertTriangleFilled size={13} aria-hidden />}{sub.text}
          </Anchor>
        )}
      </Stack>
    </Card>
  );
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
  const late = data.work.late ?? data.work.overdue;
  const responseLate = data.work.responseLate ?? 0;
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, lg: 4 }}>
      <WorkTile label={t('dashboard.openWork')} value={data.work.open} to="/work-orders"
        sub={{ text: t('home.lateCount', { count: late }), to: '/work-orders?view=overdue', alert: late > 0 }} />
      <WorkTile label={t('dashboard.dueSoon')} value={data.work.dueSoon ?? 0} to="/work-orders?view=dueSoon"
        sub={{ text: t('home.notStartedCount', { count: responseLate }), to: '/work-orders?view=responseLate' }} />
      <WorkTile label={t('home.completed30')} value={data.work.completedLast30} to={`/work-orders?tab=all&completedFrom=${since30(data)}`} />
      <WorkTile label={t('dashboard.requestsAwaiting')} value={data.work.requestsAwaiting} to="/work-requests" />
    </SimpleGrid>
  );
}

export function WorkBySite({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  if ((data.bySiteWork?.length ?? 0) < 2) return null;
  const since = since30(data);
  return (
    <Panel title={t('home.workBySite', { site: terms.site.toLowerCase() })} flush>
      <Table.ScrollContainer minWidth={520}>
        <Table verticalSpacing={8} highlightOnHover>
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
                <Table.Td><Text fz="sm" fw={500} lineClamp={1} maw={260}>{s.name}</Text></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-orders?siteId=${s.siteId}`} fz="sm" fw={600} className="cmx-code">{s.open.toLocaleString()}</Anchor></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-orders?view=overdue&siteId=${s.siteId}`} fz="sm" fw={600} className="cmx-code" style={s.late ? { color: 'var(--cmx-stopped-fg)' } : undefined}>{s.late.toLocaleString()}</Anchor></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-orders?tab=all&completedFrom=${since}&siteId=${s.siteId}`} fz="sm" className="cmx-code">{s.completedLast30.toLocaleString()}</Anchor></Table.Td>
                <Table.Td ta="end"><Anchor component={Link} to={`/work-requests?siteId=${s.siteId}`} fz="sm" className="cmx-code">{s.requestsWaiting.toLocaleString()}</Anchor></Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Panel>
  );
}

/** "Needs attention": the dashboard's urgent open work, late first, each with its next action (open the work order). */
export function UrgentWork({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const today = data.work.completedFrom ? dayjs(data.work.completedFrom).add(30, 'day').format('YYYY-MM-DD') : dayjs().format('YYYY-MM-DD');
  const items = attentionItems(data.work.urgent, today);
  if (items.length === 0) return null;
  const due = new Map(data.work.urgent.map((w) => [w.id, w.dueDate]));
  return (
    <Panel title={t('home.needsAttention')} aside={t('home.mostUrgentFirst', { count: items.length })} flush>
      <Stack gap={0}>
        {items.map((w, i) => (
          <Group key={w.id} wrap="nowrap" gap="md" px="md" py={12} style={i > 0 ? { borderBlockStart: '1px solid var(--cmx-line-row)' } : undefined}>
            <span aria-hidden style={{ width: 32, height: 32, borderRadius: 4, flexShrink: 0, display: 'inline-flex', alignItems: 'center', justifyContent: 'center',
              background: `var(--cmx-${w.late || w.priority === 'Urgent' ? 'stopped' : 'warning'}-bg)`, color: `var(--cmx-${w.late || w.priority === 'Urgent' ? 'stopped' : 'warning'}-fg)` }}>
              <IconAlertTriangleFilled size={16} />
            </span>
            <Stack gap={2} style={{ flexGrow: 1, minWidth: 0 }}>
              <Text fz="sm" fw={600} lineClamp={1}>
                <Anchor component={Link} to={`/work-orders/${w.id}`} fw={600} c="inherit"><CodeText>{w.number}</CodeText></Anchor> · {w.title}
              </Text>
              {(w.assetNumber || due.get(w.id)) && (
                <Text fz={13} c="var(--cmx-label)" lineClamp={1}>
                  {w.assetNumber && <CodeText>{w.assetNumber}</CodeText>}{w.assetNumber && due.get(w.id) ? ' · ' : ''}{due.get(w.id) && t('home.due', { date: fmtDate(due.get(w.id)) })}
                </Text>
              )}
            </Stack>
            {w.late ? <StatusChip tone="stopped" label={t('home.daysLate', { count: w.daysLate })} /> : <PriorityBadge value={w.priority} />}
            <Button component={Link} to={`/work-orders/${w.id}`} variant="default" size="sm" h={{ base: 48, sm: 36 }} style={{ flexShrink: 0 }}>{t('home.open')}</Button>
          </Group>
        ))}
      </Stack>
    </Panel>
  );
}

export function AssetSummary({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const { me, can } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, lg: can(P.assetsView) ? 5 : 4 }}>
      <Kpi label={t('dashboard.totalAssets')} value={data.totals.assets.toLocaleString()} icon={IconBox} color="action" to="/assets" />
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
    <Panel title={t('dashboard.byStatus')}>
      <Group justify="center" wrap="nowrap" align="center">
        <DonutChart size={170} thickness={26} withTooltip data={data.byStatus.map((s) => ({ name: t(`status.${s.status}`), value: s.count, color: assetStatusChartColor(s.status) }))} />
        <Stack gap={6}>
          {data.byStatus.map((s) => (
            <Anchor key={s.status} component={Link} to={`/assets?status=${s.status}`} underline="never" c="inherit">
              <Group gap={8} wrap="nowrap"><span aria-hidden style={{ width: 10, height: 10, borderRadius: 5, flexShrink: 0, background: assetStatusChartColor(s.status) }} /><StatusBadge status={s.status} /><Text fw={600}>{s.count}</Text></Group>
            </Anchor>
          ))}
        </Stack>
      </Group>
    </Panel>
  );
}

export function AssetsByCategory({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const axes = useChartAxes({ yAxisProps: { width: 170, interval: 0 } });
  return (
    <Panel title={t('dashboard.byCategory')}>
      <BarChart h={Math.max(160, data.byCategory.length * 30 + 40)} data={data.byCategory.map((c) => ({ name: c.name, count: c.count }))} dataKey="name" orientation="vertical" {...axes}
        series={[{ name: 'count', label: terms.assets, color: chartSeries(1)[0] }]} gridAxis="none" {...chartTheme} />
    </Panel>
  );
}

export function AssetsBySite({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Panel title={t('dashboard.bySite')} flush>
      <Table verticalSpacing={8}>
        <Table.Tbody>
          {data.bySite.map((s) => (
            <Table.Tr key={s.siteId}><Table.Td><Anchor component={Link} to={`/assets?siteId=${s.siteId}`} fz="sm">{s.name}</Anchor></Table.Td><Table.Td ta="end" fw={600}>{s.count}</Table.Td></Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Panel>
  );
}

export function WarrantySoon({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Panel title={t('dashboard.upcomingWarranty')} aside={<IconShieldCheck size={16} aria-hidden />}>
      {data.warrantyExpiring.length === 0 ? <Text c="dimmed" fz="sm">{t('common.noRecords')}</Text> : (
        <Stack gap={8}>
          {data.warrantyExpiring.map((a) => (
            <Group key={a.id} justify="space-between" wrap="nowrap">
              <Anchor component={Link} to={`/assets/${a.id}`} fz="sm" lineClamp={1}>{a.assetNumber} · {a.name}</Anchor>
              <Text fz="xs" c="var(--cmx-label)" style={{ whiteSpace: 'nowrap' }}>{fmtDate(a.warrantyExpiresOn)}</Text>
            </Group>
          ))}
        </Stack>
      )}
    </Panel>
  );
}

export function RecentAssets({ data }: { data: Dashboard }) {
  const { t } = useTranslation();
  return (
    <Panel title={t('dashboard.recentAssets')}>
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
    </Panel>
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
  const { can } = useAuth();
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
      <PageHeader title={t('home.overviewTitle')} subtitle={`${greeting} · ${dayjs().format('dddd DD MMM YYYY')}`} />
      {top}
      {can(P.woView) && (
        <>
          <Box mb="lg"><WorkSummary data={data} /></Box>
          {data.work.urgent.length > 0 && <Box mb="lg"><UrgentWork data={data} /></Box>}
          {(data.bySiteWork?.length ?? 0) > 1 && <Box mb="lg"><WorkBySite data={data} /></Box>}
        </>
      )}
      <Box mb="lg"><AssetSummary data={data} /></Box>
      <Grid data-help="home.sections" mb="lg">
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
