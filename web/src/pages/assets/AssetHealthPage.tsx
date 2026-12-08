import { Anchor, Badge, Button, Card, Group, MultiSelect, Pagination, ScrollArea, Select, SimpleGrid, Stack, Table, Tabs, Text, TextInput, Title, UnstyledButton } from '@mantine/core';
import { CompositeChart } from '@mantine/charts';
import { useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router';
import { useDirection } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { helpFirst } from '@/help/shell/anchor';
import dayjs from 'dayjs';
import { IconDownload, IconFilterOff, IconSearch } from '@tabler/icons-react';
import { get, toQuery } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import type { Category, HealthListResponse, HealthMap, HealthQuality, HealthQueueKey, HealthTrendDay, RiskBand } from '@/api/types';
import { CriticalityBadge } from '@/components/Badges';
import { chartTheme } from '@/components/chartColors';
import { useChartAxes } from '@/components/chartDirection';
import { useHierarchy } from '@/components/LocationPicker';
import { PageHeader } from '@/components/PageHeader';
import { pick } from '@/components/bilingual';
import { listItems } from '@/components/listLabels';
import { getSite } from '@/components/siteSwitch';
import { fmtDate, fmtNumber } from '@/components/utils';
import i18n from '@/i18n';
import { bandTone, riskTone } from './health';
import { QUEUES, cellRiskBand, gridOf, queueOf, tabOf, trendRightAxis, type HealthTab } from './heatmap';

const RISK_BANDS: RiskBand[] = ['low', 'medium', 'high', 'veryHigh'];
const PAGE_SIZES = [25, 50, 100];
const DAYS = [30, 90, 180, 365];
const SCALE = [1, 2, 3, 4, 5];
const QUEUE_COUNT: Record<HealthQueueKey, keyof HealthQuality['counts']> = {
  'no-install-date': 'noInstallDate', 'no-expected-life': 'noExpectedLife', 'not-assessed': 'notAssessed',
  'missing-specifications': 'missingSpecifications', 'below-what-stops': 'belowWhatStops',
};
/** What the ranked list and its Excel file are filtered by: the address's own values. The risk band is `band` (R16), never the health band. */
const LIST_KEYS = ['siteId', 'categoryId', 'criticality', 'band', 'consequence', 'likelihood', 'search'] as const;

/** The Asset health page (0.37.0): the risk heat map, the ranked list, the trend and the data-quality queues. Every tab and filter lives in the address, so a view can be linked. */
export function AssetHealthPage() {
  const { t } = useTranslation();
  const [params, setParams] = useSearchParams();
  const tab = tabOf(params.get('tab'));
  // Changes some of the address's values (null clears one); `keep` names the ones that survive a change of tab.
  const change = (patch: Record<string, string | null>, reset = false) => setParams((prev) => {
    const next = new URLSearchParams(reset ? [] : prev);
    if (reset) for (const k of ['siteId', 'categoryId']) if (prev.get(k)) next.set(k, prev.get(k)!);
    for (const [k, v] of Object.entries(patch)) { if (v === null || v === '') next.delete(k); else next.set(k, v); }
    return next;
  }, { replace: true });
  return (
    <>
      <PageHeader title={t('assetHealth.title')} subtitle={t('assetHealth.subtitle')} />
      <Tabs value={tab} onChange={(v) => v && change({ tab: v }, true)} keepMounted={false}>
        <Tabs.List mb="lg">
          {(['heatmap', 'list', 'trend', 'quality'] as HealthTab[]).map((x) => <Tabs.Tab key={x} value={x}>{t(`assetHealth.tab.${x}`)}</Tabs.Tab>)}
        </Tabs.List>
        <Tabs.Panel value="heatmap"><HeatMapTab params={params} change={change} /></Tabs.Panel>
        <Tabs.Panel value="list"><ListTab params={params} change={change} /></Tabs.Panel>
        <Tabs.Panel value="trend"><TrendTab params={params} change={change} /></Tabs.Panel>
        <Tabs.Panel value="quality"><QualityTab params={params} change={change} /></Tabs.Panel>
      </Tabs>
    </>
  );
}

type TabProps = { params: URLSearchParams; change: (patch: Record<string, string | null>) => void };

/** The site and category pickers the map and the list share. */
function ScopeFilters({ params, change }: TabProps) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const { data: h } = useHierarchy();
  const { data: cats } = useQuery({ queryKey: ['categories'], queryFn: () => get<Category[]>('/asset-categories') });
  return (
    <>
      <Select placeholder={terms.site} aria-label={terms.site} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={params.get('siteId')} clearable searchable w={{ base: '100%', xs: 200 }}
        onChange={(v) => change({ siteId: v, page: null })} />
      <Select placeholder={t('assets.category')} aria-label={t('assets.category')} data={(cats ?? []).map((c) => ({ value: c.id, label: pick(c.name, c.nameAr) }))} value={params.get('categoryId')} clearable searchable
        w={{ base: '100%', xs: 200 }} onChange={(v) => change({ categoryId: v, page: null })} />
    </>
  );
}

// ---------------------------------------------------------------- Heat map

function HeatMapTab({ params, change }: TabProps) {
  const filters = { siteId: params.get('siteId'), categoryId: params.get('categoryId') };
  const { data: map } = useQuery({ queryKey: ['asset-health', 'map', filters], queryFn: () => get<HealthMap>('/asset-health/map', filters) });
  return (
    <Stack>
      <Group gap="xs" wrap="wrap"><ScopeFilters params={params} change={change} /></Group>
      {map && <HeatMapView map={map} onCell={(consequence, likelihood) => change({ tab: 'list', consequence: String(consequence), likelihood: String(likelihood), band: null, page: null })} />}
    </Stack>
  );
}

/** The 5 x 5 grid: consequence across, likelihood up, each cell coloured by its risk band with the number of assets in it. Clicking a cell with assets opens the ranked list at that cell. */
export function HeatMapView({ map, onCell }: { map: HealthMap; onCell: (consequence: number, likelihood: number) => void }) {
  const { t } = useTranslation();
  const grid = gridOf(map);
  const scored = RISK_BANDS.reduce((n, b) => n + (map.bands[b] ?? 0), 0);
  return (
    <Stack gap="md">
      {map.asOf === null && scored === 0 && <Card><Text fz="sm" fw={500}>{t('assetHealth.notCalculated')}</Text><Text fz="sm" c="dimmed">{t('assetHealth.notCalculatedHint')}</Text></Card>}
      <Group align="flex-start" gap="xl" wrap="wrap">
        <Card maw="100%">
          <ScrollArea type="auto">
          <div style={{ display: 'grid', minWidth: 460, gridTemplateColumns: 'auto repeat(5, minmax(56px, 88px))', gap: 4, alignItems: 'stretch' }}>
            {grid.map((row, r) => {
              const likelihood = 5 - r;
              return [
                <Stack key={`l${likelihood}`} gap={0} justify="center" pe="xs" miw={92}>
                  <Text fz="xs" fw={600}>{likelihood}</Text>
                  <Text fz="xs" c="dimmed" lh={1.2}>{t(`assetHealth.likelihoodShort.${likelihood}`)}</Text>
                </Stack>,
                ...row.map((count, c) => {
                  const consequence = c + 1;
                  const band = cellRiskBand(consequence, likelihood);
                  const tone = riskTone(band);
                  return (
                    <UnstyledButton key={`${consequence}-${likelihood}`} data-cell={`${consequence}-${likelihood}`} data-band={band} disabled={count === 0}
                      aria-label={t('assetHealth.cellLabel', { consequence, likelihood, count, band: t(`healthTab.riskBand.${band}`) })} onClick={() => onCell(consequence, likelihood)}
                      style={{ minHeight: 56, display: 'flex', alignItems: 'center', justifyContent: 'center', borderRadius: 6, background: `var(--mantine-color-${tone}-light)`, border: `1px solid var(--mantine-color-${tone}-outline)`, cursor: count === 0 ? 'default' : 'pointer' }}>
                      <Text fz="lg" fw={count === 0 ? 400 : 700} c={count === 0 ? 'dimmed' : undefined}>{count}</Text>
                    </UnstyledButton>
                  );
                }),
              ];
            })}
            <div />
            {SCALE.map((consequence) => (
              <Stack key={`c${consequence}`} gap={0} align="center" pt={4}>
                <Text fz="xs" fw={600}>{consequence}</Text>
                <Text fz="xs" c="dimmed" ta="center" lh={1.2}>{t(`healthTab.consequence.${consequence}`)}</Text>
              </Stack>
            ))}
          </div>
          </ScrollArea>
          <Group justify="space-between" mt="sm" wrap="nowrap">
            <Text fz="xs" c="dimmed">{t('assetHealth.axisLikelihood')}</Text>
            <Text fz="xs" c="dimmed">{t('assetHealth.axisConsequence')}</Text>
          </Group>
        </Card>
        <Stack gap="xs" miw={220}>
          <Title order={5}>{t('assetHealth.byBand')}</Title>
          {[...RISK_BANDS].reverse().map((b) => (
            <Group key={b} gap="sm" justify="space-between" wrap="nowrap">
              <Badge color={riskTone(b)} variant="light" size="lg">{t(`healthTab.riskBand.${b}`)}</Badge>
              <Text fw={600}>{fmtNumber(map.bands[b] ?? 0)}</Text>
            </Group>
          ))}
          <Text fz="sm" c={map.notScored > 0 ? undefined : 'dimmed'} mt="xs">{t('assetHealth.notScored', { count: map.notScored })}</Text>
          {map.asOf && <Text fz="xs" c="dimmed">{t('healthTab.asOf', { date: fmtDate(map.asOf) })}</Text>}
          <Text fz="xs" c="dimmed" maw={260}>{t('assetHealth.mapHint')}</Text>
        </Stack>
      </Group>
    </Stack>
  );
}

// ---------------------------------------------------------------- Ranked list

/** The filters the list is asked with, from the address. */
function listFilters(params: URLSearchParams) {
  return Object.fromEntries(LIST_KEYS.map((k) => [k, params.get(k)])) as Record<(typeof LIST_KEYS)[number], string | null>;
}

function ListTab({ params, change }: TabProps) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const filters = listFilters(params);
  const page = Math.max(1, Number(params.get('page')) || 1);
  const pageSize = PAGE_SIZES.includes(Number(params.get('pageSize'))) ? Number(params.get('pageSize')) : 25;
  const { data, isFetching } = useQuery({
    queryKey: ['asset-health', 'list', filters, page, pageSize],
    queryFn: () => get<HealthListResponse>('/asset-health/list', { ...filters, page, pageSize }),
    placeholderData: (prev) => prev,
  });
  // The download can't send the site switch as a header, so it goes in the address, as other exports do.
  const xlsx = `/api/asset-health/list.xlsx${toQuery({ ...filters, cmxSite: getSite() ?? undefined, 'ui-culture': i18n.language === 'ar' ? 'ar' : 'en' })}`;
  const active = LIST_KEYS.filter((k) => params.get(k)).length;
  const set = (patch: Record<string, string | null>) => change({ ...patch, page: null });
  return (
    <Stack>
      <Card p="sm">
        <Group data-help="health.list.filters" gap="xs" align="flex-end" wrap="wrap">
          <TextInput placeholder={t('assetHealth.searchPlaceholder')} leftSection={<IconSearch size={16} />} value={filters.search ?? ''} onChange={(e) => set({ search: e.currentTarget.value || null })} w={{ base: '100%', sm: 240 }} />
          <ScopeFilters params={params} change={set} />
          <MultiSelect placeholder={filters.criticality ? undefined : t('criticality.label')} data={listItems('criticality', t, null, true)} value={filters.criticality ? filters.criticality.split(',') : []}
            onChange={(v) => set({ criticality: v.join(',') || null })} clearable w={{ base: '100%', xs: 190 }} />
          <Select placeholder={t('assetHealth.riskBandFilter')} aria-label={t('assetHealth.riskBandFilter')} data={RISK_BANDS.map((b) => ({ value: b, label: t(`healthTab.riskBand.${b}`) }))} value={filters.band} clearable
            onChange={(v) => set({ band: v })} w={{ base: '100%', xs: 170 }} />
          <Select placeholder={t('assetHealth.consequenceFilter')} aria-label={t('assetHealth.consequenceFilter')} data={SCALE.map((n) => ({ value: String(n), label: `${n} · ${t(`healthTab.consequence.${n}`)}` }))}
            value={filters.consequence} clearable onChange={(v) => set({ consequence: v })} w={{ base: '100%', xs: 170 }} />
          <Select placeholder={t('assetHealth.likelihoodFilter')} aria-label={t('assetHealth.likelihoodFilter')} data={SCALE.map((n) => ({ value: String(n), label: `${n} · ${t(`assetHealth.likelihoodShort.${n}`)}` }))}
            value={filters.likelihood} clearable onChange={(v) => set({ likelihood: v })} w={{ base: '100%', xs: 170 }} />
          <Group gap={6} ms="auto">
            {active > 0 && <Button variant="default" leftSection={<IconFilterOff size={16} />} onClick={() => change({ siteId: null, categoryId: null, criticality: null, band: null, consequence: null, likelihood: null, search: null, page: null })}>{t('common.clear')}</Button>}
            <Button data-help="health.list.export" component="a" href={xlsx} download variant="default" leftSection={<IconDownload size={16} />}>{t('assetHealth.exportXlsx')}</Button>
          </Group>
        </Group>
      </Card>
      <Card p={0}>
        <DataTable<HealthListRowRecord>
          minHeight={220} withTableBorder={false} highlightOnHover striped verticalSpacing="xs" fetching={isFetching} idAccessor="assetId"
          records={data?.rows ?? []} columns={columns(t, terms.site)} noRecordsText={t('common.noRecords')}
          totalRecords={data?.total ?? 0} recordsPerPage={pageSize} page={page} onPageChange={(n) => change({ page: String(n) })}
          recordsPerPageOptions={PAGE_SIZES} recordsPerPageLabel={t('common.perPage')} onRecordsPerPageChange={(n) => change({ pageSize: String(n), page: null })}
          paginationText={({ from, to, totalRecords }) => `${from}–${to} / ${totalRecords}`}
        />
      </Card>
    </Stack>
  );
}

type HealthListRowRecord = HealthListResponse['rows'][number];

function columns(t: (k: string, o?: Record<string, unknown>) => string, siteLabel: string) {
  return [
    { accessor: 'assetNumber', title: t('assets.number'), noWrap: true, width: 130, render: (r: HealthListRowRecord, i: number) => <Anchor {...helpFirst(i, 'health.list.first')} component={Link} to={`/assets/${r.assetId}`} fw={600} fz="sm">{r.assetNumber}</Anchor> },
    { accessor: 'name', title: t('common.name'), width: 240, render: (r: HealthListRowRecord) => <Text fz="sm" lineClamp={1}>{r.name}</Text> },
    { accessor: 'siteName', title: siteLabel, noWrap: true },
    { accessor: 'categoryName', title: t('assets.category'), noWrap: true, render: (r: HealthListRowRecord) => r.categoryName ?? '—' },
    { accessor: 'criticality', title: t('criticality.label'), noWrap: true, render: (r: HealthListRowRecord) => <CriticalityBadge value={r.criticality} /> },
    { accessor: 'consequence', title: t('assetHealth.col.consequence'), textAlign: 'center' as const },
    { accessor: 'health', title: t('assetHealth.col.health'), noWrap: true, render: (r: HealthListRowRecord) => r.health === null ? <Text fz="sm" c="dimmed">{t('healthTab.noScore')}</Text>
      : <Badge color={bandTone(r.band)} variant="light">{r.health}{r.band ? ` · ${t(`healthTab.band.${r.band}`)}` : ''}</Badge> },
    { accessor: 'likelihood', title: t('assetHealth.col.likelihood'), textAlign: 'center' as const, render: (r: HealthListRowRecord) => r.likelihood ?? '—' },
    { accessor: 'risk', title: t('assetHealth.col.risk'), noWrap: true, render: (r: HealthListRowRecord) => r.risk === null || !r.riskBand ? '—'
      : <Badge color={riskTone(r.riskBand)} variant="light">{r.risk} · {t(`healthTab.riskBand.${r.riskBand}`)}</Badge> },
    { accessor: 'topContributor', title: t('assetHealth.col.top'), noWrap: true, render: (r: HealthListRowRecord, i: number) => <span {...helpFirst(i, 'health.list.reasons')}>{r.topContributor ? t(`healthTab.contributorName.${r.topContributor}`) : '—'}</span> },
    { accessor: 'endOfLife', title: t('assetHealth.col.endOfLife'), noWrap: true, render: (r: HealthListRowRecord) => fmtDate(r.endOfLife) },
    { accessor: 'mrr', title: t('assetHealth.col.mrr'), noWrap: true, render: (r: HealthListRowRecord) => r.mrr === null ? '—'
      : <Group gap={4} wrap="nowrap" justify="flex-end"><Text fz="sm">{fmtNumber(r.mrr)}%</Text>{r.mrrFlag && <Badge color="orange" variant="light" size="sm">{t('healthTab.mrrFlag')}</Badge>}</Group> },
  ];
}

// ---------------------------------------------------------------- Trend

function TrendTab({ params, change }: TabProps) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const { data: h } = useHierarchy();
  const days = DAYS.includes(Number(params.get('days'))) ? Number(params.get('days')) : 90;
  const siteId = params.get('siteId');
  const { data } = useQuery({ queryKey: ['asset-health', 'trend', days, siteId], queryFn: () => get<HealthTrendDay[]>('/asset-health/trend', { days, siteId }) });
  return (
    <Stack>
      <Group gap="xs" wrap="wrap">
        <Select placeholder={terms.site} aria-label={terms.site} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId} clearable searchable w={{ base: '100%', xs: 200 }} onChange={(v) => change({ siteId: v })} />
        <Select aria-label={t('assetHealth.period')} data={DAYS.map((d) => ({ value: String(d), label: t('assetHealth.days', { count: d }) }))} value={String(days)} allowDeselect={false} w={{ base: '100%', xs: 170 }} onChange={(v) => change({ days: v })} />
      </Group>
      <Card>
        <Title order={5}>{t('assetHealth.trendTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="md">{t('assetHealth.trendHint')}</Text>
        {data && <TrendChart days={data} />}
      </Card>
    </Stack>
  );
}

/** Risk bands stacked, day by day, with the average health as a line on its own 0 to 100 axis. A day without an average leaves a gap in the line. */
export function TrendChart({ days }: { days: HealthTrendDay[] }) {
  const { t } = useTranslation();
  const axes = useChartAxes();
  const { dir } = useDirection();
  if (days.length < 2) return <Text fz="sm" c="dimmed">{t('assetHealth.noTrend')}</Text>;
  const data = days.map((d) => ({ day: dayjs(d.day).format('DD MMM'), low: d.low, medium: d.medium, high: d.high, veryHigh: d.veryHigh, averageHealth: d.averageHealth }));
  return (
    <CompositeChart h={320} data={data} dataKey="day" {...axes} {...chartTheme} withLegend withDots={false} connectNulls={false} curveType="linear" withRightYAxis tickLine="x"
      rightYAxisProps={trendRightAxis(dir)}
      series={[
        ...RISK_BANDS.map((b) => ({ name: b, label: t(`healthTab.riskBand.${b}`), color: `${riskTone(b)}.5`, type: 'area' as const })),
        { name: 'averageHealth', label: t('assetHealth.averageHealth'), color: 'var(--cmx-ink-2)', type: 'line' as const, yAxisId: 'right', strokeDasharray: '4 3' },
      ]}
      areaProps={{ stackId: 'bands', fillOpacity: 0.55 }} valueFormatter={(v) => fmtNumber(v)} />
  );
}

// ---------------------------------------------------------------- Data quality

function QualityTab({ params, change }: TabProps) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const queue = queueOf(params.get('queue'));
  const page = Math.max(1, Number(params.get('page')) || 1);
  const { data } = useQuery({ queryKey: ['asset-health', 'quality', queue, page], queryFn: () => get<HealthQuality>('/asset-health/quality', { queue, page }), placeholderData: (prev) => prev });
  const total = data ? data.counts[QUEUE_COUNT[queue]] : 0;
  const pages = Math.max(1, Math.ceil(total / 100));
  return (
    <Stack>
      <Text fz="sm" c="dimmed">{t('assetHealth.qualityHint')}</Text>
      <SimpleGrid cols={{ base: 1, sm: 2, lg: 5 }} spacing="xs">
        {QUEUES.map((q) => (
          <Button key={q} variant={q === queue ? 'filled' : 'default'} onClick={() => change({ queue: q, page: null })} styles={{ inner: { justifyContent: 'space-between' }, label: { whiteSpace: 'normal' } }} h="auto" py={8}
            rightSection={<Badge variant={q === queue ? 'white' : 'light'} color={q === queue ? undefined : 'gray'}>{data ? fmtNumber(data.counts[QUEUE_COUNT[q]]) : '…'}</Badge>}>
            {t(`assetHealth.queue.${q}`)}
          </Button>
        ))}
      </SimpleGrid>
      <Card p={0}>
        <Text fz="sm" c="dimmed" p="md" pb="xs">{t(`assetHealth.queueHint.${queue}`)}</Text>
        <Table.ScrollContainer minWidth={420}>
          <Table verticalSpacing="xs" fz="sm" highlightOnHover>
            <Table.Thead><Table.Tr><Table.Th>{t('assets.number')}</Table.Th><Table.Th>{t('common.name')}</Table.Th><Table.Th>{terms.site}</Table.Th></Table.Tr></Table.Thead>
            <Table.Tbody>
              {(data?.rows ?? []).map((r) => (
                <Table.Tr key={r.assetId}>
                  <Table.Td><Anchor component={Link} to={`/assets/${r.assetId}`} fw={600} fz="sm">{r.assetNumber}</Anchor></Table.Td>
                  <Table.Td>{r.name}</Table.Td>
                  <Table.Td>{r.siteName}</Table.Td>
                </Table.Tr>
              ))}
              {data && data.rows.length === 0 && <Table.Tr><Table.Td colSpan={3}><Text c="dimmed" ta="center" py="md">{t('assetHealth.queueEmpty')}</Text></Table.Td></Table.Tr>}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
        {pages > 1 && <Group justify="center" p="md"><Pagination total={pages} value={Math.min(page, pages)} onChange={(n) => change({ page: String(n) })} /></Group>}
      </Card>
    </Stack>
  );
}
