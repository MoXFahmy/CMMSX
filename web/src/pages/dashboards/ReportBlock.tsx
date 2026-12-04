import { Anchor, Card, Group, Stack, Table, Text } from '@mantine/core';
import { BarChart, DonutChart } from '@mantine/charts';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import type { ReportResult } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { useChartAxes } from '@/components/chartDirection';
import { CHART_HIGHLIGHT, chartSeries, chartTheme, groupSlices, isCurrentPeriod, sliceColor } from '@/components/chartColors';
import { fmtNumber, fmtPrice } from '@/components/utils';
import { rowLink, treeRows } from '@/pages/reports/reportCells';
import { useReportFmt } from '@/pages/reports/reportFmt';
import { ReportKpis } from '@/pages/reports/ReportKpis';
import { shownColumns } from '@/pages/reports/savedReports';
import { MAX_QUEUE_ROWS, type ReportView } from './dashboards';

/** The first rows a report table shows on a dashboard; "Open report" has the rest. */
const TABLE_ROWS = MAX_QUEUE_ROWS;

const clip = (v: string) => (v.length > 16 ? `${v.slice(0, 15)}…` : v);

/**
 * A report's result on a dashboard (0.36.0), drawn with the report page's own pieces: the summary figures (`ReportKpis`), the chart
 * (as the report chooses it, in the reading direction) or the first rows of the table. A view the report can't give (no chart, no summary,
 * or the chosen columns leave the chart out) falls back to the table.
 */
export function ReportBlock({ data, columns, view, groupBy }: { data: ReportResult; columns: string[] | null; view: ReportView; groupBy?: string | null }) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const fmt = useReportFmt();
  const shown = shownColumns(data.columns, columns);
  const ch = data.chart;
  const chartRows = treeRows(data.rows).slice(0, ch?.type === 'donut' ? 200 : 15);
  const monthAxis = ch?.x === 'month' || (ch?.x === 'group' && groupBy === 'month');
  const horizontal = chartRows.length > 6 && !monthAxis;
  const axes = useChartAxes({ yAxisProps: horizontal ? { width: 110, interval: 0, tickFormatter: (v: unknown) => clip(String(v)) } : undefined });
  const chartOk = !!ch && chartRows.length > 0 && shown.some((c) => c.key === ch.x) && ch.series.every((s) => shown.some((c) => c.key === s));
  const label = (k: string) => data.columns.find((c) => c.key === k)?.label ?? k;
  const chartFmt = (v: number) => (data.columns.find((c) => ch?.series.includes(c.key))?.type === 'currency' ? fmtPrice(v, currency, 0) : fmtNumber(v));

  if (view === 'summary' && data.summary.length > 0) return <ReportKpis summary={data.summary} fmt={fmt} />;
  if (view === 'chart' && ch && chartOk) {
    if (ch.type === 'donut') {
      const slices = groupSlices(chartRows.map((r) => ({ name: String(r[ch.x]), value: Number(r[ch.series[0]] ?? 0) })), t('rep.other'));
      return (
        <Group justify="center" gap="lg" wrap="wrap">
          <DonutChart size={180} thickness={28} withTooltip valueFormatter={chartFmt} data={slices.map((r, i) => ({ name: r.name, value: r.value, color: sliceColor(i) }))} />
          <Stack gap={4}>{slices.map((r, i) => (
            <Group key={i} gap={8} wrap="nowrap"><span style={{ width: 10, height: 10, borderRadius: 5, background: sliceColor(i), flexShrink: 0 }} /><Text fz="sm">{r.name}</Text><Text fz="sm" c="dimmed">{fmtNumber(r.value)}</Text></Group>
          ))}</Stack>
        </Group>
      );
    }
    const colors = chartSeries(ch.series.length);
    return (
      <BarChart h={horizontal ? Math.min(360, chartRows.length * 26 + 50) : 240}
        data={ch.series.length === 1 ? chartRows.map((r) => (isCurrentPeriod(r[ch.x]) ? { ...r, color: CHART_HIGHLIGHT } : r)) : chartRows}
        dataKey={ch.x} type={ch.stacked ? 'stacked' : 'default'} withLegend={ch.series.length > 1} valueFormatter={chartFmt}
        orientation={horizontal ? 'vertical' : 'horizontal'} {...axes} {...chartTheme}
        series={ch.series.map((s, i) => ({ name: s, label: label(s), color: colors[i] }))} />
    );
  }
  const rows = data.rows.slice(0, TABLE_ROWS);
  if (shown.length === 0 || rows.length === 0) return <Text c="dimmed" fz="sm">{t('rep.noData')}</Text>;
  return (
    <Stack gap={6}>
      <Card p={0} withBorder={false}>
        <Table.ScrollContainer minWidth={0}>
          <Table striped verticalSpacing="xs" fz="sm">
            <Table.Thead><Table.Tr>{shown.map((c) => <Table.Th key={c.key} ta={c.type === 'text' || c.type === 'date' || c.type === 'plan' ? 'start' : 'end'}>{c.label}</Table.Th>)}</Table.Tr></Table.Thead>
            <Table.Tbody>
              {rows.map((r, ri) => (
                <Table.Tr key={ri}>
                  {shown.map((c, ci) => {
                    const v = fmt(r[c.key], c.type);
                    const to = ci === 0 ? rowLink(r, data.key) : null;
                    return (
                      <Table.Td key={c.key} ta={c.type === 'text' || c.type === 'date' || c.type === 'plan' ? 'start' : 'end'} style={c.type === 'text' ? undefined : { whiteSpace: 'nowrap' }}>
                        {to ? <Anchor component={Link} to={to} fz="sm">{v}</Anchor> : v}
                      </Table.Td>
                    );
                  })}
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      </Card>
      {data.rows.length > rows.length && <Text fz="xs" c="dimmed">{t('dashboards.showingRows', { shown: rows.length, total: data.rows.length })}</Text>}
    </Stack>
  );
}
