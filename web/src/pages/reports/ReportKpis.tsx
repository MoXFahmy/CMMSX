import type { ReactNode } from 'react';
import { Card, SimpleGrid, Text } from '@mantine/core';
import { Link } from 'react-router';
import type { ReportColumnType, ReportKpi } from '@/api/types';

/**
 * A report's summary figures. A figure with `listQuery` (0.31.0, e.g. "Flagged, still to check") is a link to the work order
 * list with that query, the same address a report row with `listQuery` opens.
 */
export function ReportKpis({ summary, fmt }: { summary: ReportKpi[]; fmt: (v: unknown, type: ReportColumnType) => ReactNode }) {
  if (summary.length === 0) return null;
  return (
    <SimpleGrid cols={{ base: 2, md: summary.length }}>
      {summary.map((s) => {
        const body = <><Text className="cmx-label">{s.label}</Text><Text fz={26} fw={600} lh={1.3} className="cmx-code">{fmt(s.value, s.type)}</Text></>;
        return s.listQuery
          ? <Card key={s.label} p="md" component={Link} to={`/work-orders?${s.listQuery}`} className="kpi-card">{body}</Card>
          : <Card key={s.label} p="md">{body}</Card>;
      })}
    </SimpleGrid>
  );
}
