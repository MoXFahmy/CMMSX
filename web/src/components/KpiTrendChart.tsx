import { LineChart } from '@mantine/charts';
import { useDirection } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import dayjs from 'dayjs';
import { useChartAxes } from '@/components/chartDirection';
import { chartSeries, chartTheme } from '@/components/chartColors';
import { fmtNumber } from '@/components/utils';
import { axesFor, toChartData, type KpiSeries, type KpiTrend } from '@/pages/reports/kpiTrend';

/**
 * KPI trends (0.36.0) as lines, one per KPI, month by month. Percent sits on its own axis next to counts, hours or money (see `axesFor`);
 * right to left, the months run from the right and the axes swap sides. A month with no figure is a gap in the line, not a zero.
 */
export function KpiTrendChart({ trend, currency, h = 340 }: { trend: KpiTrend; currency: string; h?: number }) {
  const { t } = useTranslation();
  const { dir } = useDirection();
  const axes = useChartAxes();
  const { right } = axesFor(trend.series);
  const colors = chartSeries(trend.series.length);
  const unit = (s: KpiSeries) => (s.unit === 'percent' ? ' (%)' : s.unit === 'hours' ? ` (${t('rep.kpis.hoursShort')})` : s.unit === 'money' ? ` (${currency})` : '');
  return (
    <LineChart h={h} data={toChartData(trend, (m) => dayjs(`${m}-01`).format('MMM YYYY'))} dataKey="month" {...axes} {...chartTheme}
      series={trend.series.map((s, i) => ({ name: s.key, label: `${s.name}${unit(s)}`, color: colors[i], yAxisId: right.includes(s.key) ? 'right' : 'left' }))}
      withRightYAxis={right.length > 0}
      rightYAxisProps={dir === 'rtl' ? { orientation: 'left', tick: { transform: 'translate(-10, 0)', fontSize: 12, fill: 'currentColor' } } : undefined}
      valueFormatter={(v) => fmtNumber(v)} withLegend legendProps={{ verticalAlign: 'bottom' }} curveType="linear" withDots connectNulls={false} />
  );
}
