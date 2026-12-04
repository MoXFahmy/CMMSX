import { Card, Stack, Table, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { ReportResult } from '@/api/types';
import { ReportCell } from '@/pages/reports/ReportCell';
import { chartRowsOf, ReportChart } from '@/pages/reports/ReportChart';
import { useReportFmt } from '@/pages/reports/reportFmt';
import { ReportKpis } from '@/pages/reports/ReportKpis';
import { shownColumns } from '@/pages/reports/savedReports';
import { MAX_QUEUE_ROWS, type ReportView } from './dashboards';

/** The first rows a report table shows on a dashboard; "Open report" has the rest. */
const TABLE_ROWS = MAX_QUEUE_ROWS;

/**
 * A report's result on a dashboard (0.36.0), drawn with the report page's own pieces: the summary figures (`ReportKpis`), the chart
 * (`ReportChart`, compact) or the first rows of the table (`ReportCell`, so plan badges, status chips, links and tree indentation match the
 * report page). A view the report can't give (no chart, no summary, or the chosen columns leave the chart out) falls back to the table.
 */
export function ReportBlock({ data, columns, view, groupBy }: { data: ReportResult; columns: string[] | null; view: ReportView; groupBy?: string | null }) {
  const { t } = useTranslation();
  const fmt = useReportFmt();
  const shown = shownColumns(data.columns, columns);
  const ch = data.chart;
  const chartOk = !!ch && chartRowsOf(data).length > 0 && shown.some((c) => c.key === ch.x) && ch.series.every((s) => shown.some((c) => c.key === s));

  if (view === 'summary' && data.summary.length > 0) return <ReportKpis summary={data.summary} fmt={fmt} />;
  if (view === 'chart' && chartOk) return <ReportChart data={data} groupBy={groupBy} compact />;
  // The first rows in the report's own order (a tree report keeps its levels and indentation).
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
                  {shown.map((c, ci) => (
                    <Table.Td key={c.key} ta={c.type === 'text' || c.type === 'date' || c.type === 'plan' ? 'start' : 'end'} style={c.type === 'text' ? undefined : { whiteSpace: 'nowrap' }}>
                      <ReportCell row={r} column={c} index={ci} reportKey={data.key} fmt={fmt} />
                    </Table.Td>
                  ))}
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
