import { Alert, Card, Center, Group, Loader, MultiSelect, Select, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { useHierarchy } from '@/components/LocationPicker';
import { KpiTrendChart } from '@/components/KpiTrendChart';
import { DEFAULT_KPIS, MAX_KPIS, MONTH_CHOICES, trendQuery, type KpiDef, type KpiTrend } from './kpiTrend';

/**
 * KPI trends (0.36.0): up to ten KPIs month by month over the last 3 to 24 months, on every site the person sees or one of them. The
 * choices live in the address (?keys=a,b&months=12&siteId=…), so a view can be bookmarked or shared. Each month's figure is what the
 * KPI's report shows for that month.
 */
export function KpiTrendsPage() {
  const { t } = useTranslation();
  const { me } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const [params, setParams] = useSearchParams();
  const set = (patch: Record<string, string | null>) => {
    const n = new URLSearchParams(params);
    // null drops a choice; an empty string is kept (no KPIs chosen is a choice too, not the default).
    for (const [k, v] of Object.entries(patch)) { if (v !== null) n.set(k, v); else n.delete(k); }
    setParams(n, { replace: true });
  };
  const { data: defs, isLoading } = useQuery({ queryKey: ['kpis'], queryFn: () => get<KpiDef[]>('/kpis') });
  const { data: h } = useHierarchy();
  const asked = params.has('keys') ? (params.get('keys') ?? '').split(',').filter(Boolean) : DEFAULT_KPIS;
  // Only KPIs this person may see, at most ten.
  const keys = asked.filter((k) => defs?.some((d) => d.key === k)).slice(0, MAX_KPIS);
  const fromAddress = Number(params.get('months'));
  const months = (MONTH_CHOICES as readonly number[]).includes(fromAddress) ? fromAddress : 12;
  const siteId = params.get('siteId') || null;
  const { data, isFetching, error } = useQuery({
    queryKey: ['kpi-trend', keys, months, siteId], queryFn: () => get<KpiTrend>('/kpis/trend', trendQuery(keys, months, siteId)),
    enabled: keys.length > 0, placeholderData: (prev) => prev,
  });

  return (
    <>
      <PageHeader crumbs={[{ label: t('rep.title'), to: '/reports' }, { label: t('rep.kpis.title') }]} title={t('rep.kpis.title')} subtitle={t('rep.kpis.subtitle')} />
      <Card p="sm" mb="md">
        <Group gap="xs" wrap="wrap" align="flex-end">
          <MultiSelect data-help="rep.kpis.choose" label={t('rep.kpis.choose')} w={460} searchable clearable maxValues={MAX_KPIS} placeholder={keys.length ? undefined : t('rep.kpis.choosePlaceholder')}
            data={(defs ?? []).map((d) => ({ value: d.key, label: d.name }))} value={keys} onChange={(v) => set({ keys: v.join(',') })} />
          <Select data-help="rep.kpis.period" label={t('rep.kpis.period')} w={180} allowDeselect={false} value={String(months)} onChange={(v) => set({ months: v === '12' ? null : v })}
            data={MONTH_CHOICES.map((m) => ({ value: String(m), label: t(`rep.kpis.range.${m}`) }))} />
          <Select label={t('rep.kpis.site')} w={220} clearable placeholder={t('common.all')} value={siteId} onChange={(v) => set({ siteId: v })}
            data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} />
          {isFetching && <Loader size="sm" mb={8} />}
        </Group>
        <Text fz="xs" c="dimmed" mt={6}>{t('rep.kpis.hint', { max: MAX_KPIS })}</Text>
      </Card>
      {isLoading && <Center h={200}><Loader /></Center>}
      {error && <Alert color="red" mb="md">{(error as Error).message}</Alert>}
      {defs && keys.length === 0 && <Alert color="gray" variant="light">{t('rep.kpis.pickOne')}</Alert>}
      {keys.length > 0 && data && <Card data-help="rep.kpis.chart" p="md"><KpiTrendChart trend={data} currency={currency} /></Card>}
    </>
  );
}
