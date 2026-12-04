import { Anchor, Badge, Group, Text } from '@mantine/core';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import type { ReportColumnType } from '@/api/types';
import { StatusChip } from '@/components/StatusChip';
import type { Tone } from '@/components/tones';
import { PLAN_PARTS, planText, rowLink, statusColor, type PlanCell } from './reportCells';

const STATUS_TONE: Record<'red' | 'orange' | 'gray', Tone> = { red: 'stopped', orange: 'warning', gray: 'neutral' };
const PLAN_COLORS: Record<(typeof PLAN_PARTS)[number], string> = { done: 'green', late: 'orange', missed: 'red', cancelled: 'gray', planned: 'gray' };

/** A month of the PM annual plan (0.14.0): small coloured counts, with the counts in words for screen readers. */
function PlanCellView({ cell }: { cell: PlanCell | null }) {
  const { t } = useTranslation();
  if (!cell || PLAN_PARTS.every((k) => cell[k] === 0)) return null;
  return (
    <Group gap={2} wrap="nowrap" aria-label={planText(cell, t)} title={planText(cell, t)}>
      {PLAN_PARTS.filter((k) => cell[k] > 0).map((k) => <Badge key={k} size="xs" variant={k === 'planned' ? 'outline' : 'filled'} color={PLAN_COLORS[k]}>{cell[k]}</Badge>)}
    </Group>
  );
}

/** One cell of a report table, as the report page draws it: plan badges, tree indentation, row links, status chips. Shared with the dashboard widgets. */
export function ReportCell({ row: r, column: c, index: i, reportKey, fmt }:
  { row: Record<string, unknown>; column: { key: string; type: ReportColumnType }; index: number; reportKey: string; fmt: (v: unknown, type: ReportColumnType) => string }) {
  if (c.type === 'plan') return <PlanCellView cell={r[c.key] as PlanCell | null} />;
  const v = fmt(r[c.key], c.type);
  const to = i === 0 ? rowLink(r, reportKey) : null;
  // A tree report (0.14.0): the first column is indented by level, the upper levels in bold.
  if (i === 0 && typeof r.level === 'number') {
    const style = { paddingInlineStart: Number(r.level) * 20, fontWeight: r.level === 0 ? 700 : r.level === 1 ? 600 : 400 };
    return to ? <Anchor component={Link} to={to} fz="sm" style={style}>{v}</Anchor> : <Text fz="sm" style={style}>{v}</Text>;
  }
  if (to) return <Anchor component={Link} to={to} fz="sm">{v}</Anchor>;
  if (c.key === 'status' && typeof r[c.key] === 'string') return <StatusChip tone={STATUS_TONE[statusColor(r)]} label={v} />;
  return <Text fz="sm" c={c.key === 'daysLate' && r[c.key] ? 'var(--cmx-stopped-fg)' : undefined} fw={c.key === 'total' ? 600 : undefined}>{v}</Text>;
}
