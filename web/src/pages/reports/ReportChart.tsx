import { BarChart, DonutChart } from '@mantine/charts';
import { Group, Stack, Text, useDirection } from '@mantine/core';
import { useMediaQuery } from '@mantine/hooks';
import { useTranslation } from 'react-i18next';
import type { ReportResult } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { useChartAxes } from '@/components/chartDirection';
import { CHART_HIGHLIGHT, chartSeries, chartTheme, groupSlices, isCurrentPeriod, sliceColor } from '@/components/chartColors';
import { fmtNumber, fmtPrice } from '@/components/utils';
import { treeRows } from './reportCells';
import { useReportFmt } from './reportFmt';

/** The rows a report's chart draws: a tree report's top level, at most 15 bars (200 slices). */
export const chartRowsOf = (data: ReportResult) => treeRows(data.rows).slice(0, data.chart?.type === 'donut' ? 200 : 15);

/**
 * A report's chart, as the report page draws it (bars or a donut, in the reading direction). `compact` is for a dashboard widget: a shorter
 * chart, a smaller donut and narrow axis labels; without it the sizes are the report page's own.
 */
export function ReportChart({ data, groupBy, compact = false }: { data: ReportResult; groupBy?: string | null; compact?: boolean }) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const fmt = useReportFmt();
  const narrow = useMediaQuery('(max-width: 48em)') || compact;
  const axisW = narrow ? 110 : 240;
  const clip = (v: string) => { const max = narrow ? 14 : 34; return v.length > max ? `${v.slice(0, max - 1)}…` : v; };
  const { dir } = useDirection();
  // Single-line category labels (Recharts would otherwise wrap long names onto several lines).
  const AxisTick = ({ x, y, payload }: { x: number; y: number; payload: { value: unknown } }) => (
    <text x={x} y={y} dy={4} textAnchor={dir === 'rtl' ? 'start' : 'end'} fontSize={12} fill="var(--mantine-color-dimmed)"><title>{String(payload.value)}</title>{clip(String(payload.value))}</text>
  );
  const ch = data.chart;
  const chartRows = chartRowsOf(data);
  const monthAxis = ch?.x === 'month' || (ch?.x === 'group' && groupBy === 'month');
  const barColors = chartSeries(ch?.series.length ?? 0);
  const slices = ch?.type === 'donut' ? groupSlices(chartRows.map((r) => ({ name: String(r[ch.x]), value: Number(r[ch.series[0]] ?? 0) })), t('rep.other')) : [];
  const horizontalBars = chartRows.length > 6 && !monthAxis;
  const axes = useChartAxes({ yAxisProps: horizontalBars ? { width: axisW, interval: 0, tick: AxisTick } : undefined });
  const label = (k: string) => data.columns.find((c) => c.key === k)?.label ?? k;
  const chartFmt = (v: number) => (data.columns.find((c) => ch?.series.includes(c.key))?.type === 'currency' ? fmtPrice(v, currency, 0) : fmtNumber(v));
  if (!ch || chartRows.length === 0) return null;
  return ch.type === 'donut'
    ? <Group justify="center" gap={compact ? 'lg' : 'xl'} wrap="wrap">
        <DonutChart size={compact ? 180 : 220} thickness={compact ? 28 : 34} withTooltip valueFormatter={chartFmt}
          data={slices.map((r, i) => ({ name: r.name, value: r.value, color: sliceColor(i) }))} />
        <Stack gap={4}>{slices.map((r, i) => <Group key={i} gap={8} wrap="nowrap"><span style={{ width: 10, height: 10, borderRadius: 5, background: sliceColor(i) }} /><Text fz="sm">{r.name}</Text><Text fz="sm" c="dimmed">{fmt(r.value, 'currency')}</Text></Group>)}</Stack>
      </Group>
    : <BarChart h={Math.min(compact ? 300 : 420, Math.max(220, chartRows.length * (monthAxis ? 0 : 28) + 60))}
        data={ch.series.length === 1 ? chartRows.map((r) => (isCurrentPeriod(r[ch.x]) ? { ...r, color: CHART_HIGHLIGHT } : r)) : chartRows}
        dataKey={ch.x} type={ch.stacked ? 'stacked' : 'default'} withLegend={ch.series.length > 1} valueFormatter={chartFmt}
        orientation={horizontalBars ? 'vertical' : 'horizontal'}
        {...axes} {...chartTheme}
        series={ch.series.map((s, i) => ({ name: s, label: label(s), color: barColors[i] }))} />;
}
