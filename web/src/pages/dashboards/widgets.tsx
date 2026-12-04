import { Anchor, Button, Group, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconExternalLink } from '@tabler/icons-react';
import { get } from '@/api/client';
import type { Paged, WorkOrderListItem } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { BulletinList } from '@/components/BulletinList';
import { KpiTrendChart } from '@/components/KpiTrendChart';
import { PriorityBadge } from '@/components/WorkBadges';
import { fmtDate } from '@/components/utils';
import { CARD_INFO, type HomeCardType } from '@/pages/home/cards';
import { useDashboard } from '@/pages/home/DashboardSections';
import { CardView } from '@/pages/home/HomeCards';
import { trendQuery, type KpiTrend } from '@/pages/reports/kpiTrend';
import { isSecureUrl, queueRequest, type WidgetView } from './dashboards';
import { ReportWidget, SavedReportWidget } from './ReportWidgets';
import { UnavailableWidget, WidgetFailed, WidgetFrame, WidgetLoading } from './WidgetFrame';

/** A home card shown as a widget: the card as the home page draws it (it has its own title and link). */
function CardWidget({ w }: { w: WidgetView }) {
  const type = w.cardType as HomeCardType | null | undefined;
  const info = type ? CARD_INFO[type] : undefined;
  const { data } = useDashboard(info?.group === 'dashboard');
  return type && info ? <CardView card={{ type }} dashboard={data} /> : <UnavailableWidget />;
}

function KpiWidget({ w }: { w: WidgetView }) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const keys = w.kpiKeys ?? [];
  const months = w.months ?? 12;
  const siteId = w.siteId ?? null;
  const { data, isLoading, error } = useQuery({ queryKey: ['kpi-trend', keys, months, siteId], queryFn: () => get<KpiTrend>('/kpis/trend', trendQuery(keys, months, siteId)), enabled: keys.length > 0 });
  const link = `/reports/kpis?keys=${encodeURIComponent(keys.join(','))}&months=${months}${siteId ? `&siteId=${siteId}` : ''}`;
  return (
    <WidgetFrame title={w.title || t('rep.kpis.title')} to={link} linkLabel={t('dashboards.openKpis')}>
      {isLoading ? <WidgetLoading /> : error ? <WidgetFailed error={error} /> : data && <KpiTrendChart trend={data} currency={me?.tenant.settings.currency ?? 'USD'} h={260} />}
    </WidgetFrame>
  );
}

/** A work queue: the top of a work order list for the stored query (the list's own parser), ten rows at most; each row opens the work order. */
function QueueWidget({ w }: { w: WidgetView }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const req = queueRequest(w.query, can);
  const { data, isLoading, error } = useQuery({ queryKey: ['dashboard-queue', req.query], queryFn: () => get<Paged<WorkOrderListItem>>(req.path, req.query) });
  const rows = data?.items ?? [];
  return (
    <WidgetFrame title={w.title || t('dashboards.queue')} to={req.link} linkLabel={t('dashboards.openList')}>
      {isLoading ? <WidgetLoading /> : error ? <WidgetFailed error={error} /> : rows.length === 0 ? <Text c="dimmed" fz="sm">{t('dashboards.queueEmpty')}</Text> : (
        <Stack gap={8}>
          {rows.map((r) => (
            <Group key={r.id} justify="space-between" wrap="nowrap" gap="xs">
              <Stack gap={0} style={{ minWidth: 0 }}>
                <Anchor component={Link} to={`/work-orders/${r.id}`} fz="sm" lineClamp={1}>{`${r.number} · ${r.title}`}</Anchor>
                <Text fz="xs" c="var(--cmx-label)" lineClamp={1}>{[r.assetNumber ?? r.siteName, r.dueDate ? t('home.due', { date: fmtDate(r.dueDate) }) : null].filter(Boolean).join(' · ')}</Text>
              </Stack>
              <div style={{ flexShrink: 0 }}><PriorityBadge value={r.priority} /></div>
            </Group>
          ))}
          {data && data.total > rows.length && <Text fz="xs" c="dimmed">{t('dashboards.showingRows', { shown: rows.length, total: data.total })}</Text>}
        </Stack>
      )}
    </WidgetFrame>
  );
}

/** An embedded BI link: https only, in a new tab, with no referrer or opener. */
function LinkWidget({ w }: { w: WidgetView }) {
  const { t } = useTranslation();
  const ok = isSecureUrl(w.url);
  return (
    <WidgetFrame title={w.title || t('dashboards.types.link')}>
      {ok ? <Button component="a" href={w.url ?? undefined} target="_blank" rel="noopener noreferrer" variant="light" rightSection={<IconExternalLink size={16} />}>{w.label}</Button>
        : <Text c="dimmed" fz="sm">{w.label}</Text>}
    </WidgetFrame>
  );
}

/** One widget as the person looking is allowed to see it. A widget they may not see keeps its place and size. */
export function Widget({ w }: { w: WidgetView }) {
  const { t } = useTranslation();
  if (!w.available) return <UnavailableWidget />;
  switch (w.type) {
    case 'card': return <CardWidget w={w} />;
    case 'report': return <ReportWidget w={w} />;
    case 'saved-report': return <SavedReportWidget w={w} />;
    case 'kpi-trend': return <KpiWidget w={w} />;
    case 'queue': return <QueueWidget w={w} />;
    case 'link': return <LinkWidget w={w} />;
    case 'bulletin': return <WidgetFrame title={w.title || t('home.cards.bulletin')}><BulletinList /></WidgetFrame>;
    default: return null;
  }
}
