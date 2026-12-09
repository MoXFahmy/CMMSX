import { useState } from 'react';
import { Alert, Anchor, Badge, Button, Card, Center, Group, Loader, Modal, Pagination, Select, Stack, Table, Text, Textarea } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconArrowBackUp, IconCheck, IconX } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { helpFirst } from '@/help/shell/anchor';
import { useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { CodeText } from '@/components/CodeText';
import { fmtDateTime, fmtPrice, fmtQty, notifyError, notifySuccess } from '@/components/utils';
import {
  CHANGE_LINE_PAGE, CHANGE_LIST_PAGE, CHANGE_STATUSES, changeActions, hiddenLines, resultCounts,
  type ChangeStatus, type LineResult, type StockChange, type StockChangeLine, type StockChangeList, type StockChangeSummary,
} from './stockChanges';
import { oneDecimal, type StockFour } from './stockLevels';

const STATUS_TONE: Record<ChangeStatus, string> = { Proposed: 'blue', Applied: 'teal', Rejected: 'red', Withdrawn: 'gray' };
const RESULT_TONE: Record<LineResult, string> = { Pending: 'gray', Applied: 'teal', SkippedChanged: 'orange', SkippedGone: 'orange' };
const fourText = (f: StockFour) => [f.min, f.reorder, f.max, f.reorderQuantity].map((n) => fmtQty(n)).join(' / ');

export function ChangeStatusBadge({ status }: { status: ChangeStatus }) {
  const { t } = useTranslation();
  return <Badge variant="light" color={STATUS_TONE[status]}>{t(`stock.changes.status.${status}`)}</Badge>;
}

// ---------------------------------------------------------------- The list

/** The changes, newest first: number, who proposed it and when, its status and how many levels it holds. */
export function ChangesList({ rows }: { rows: StockChangeSummary[] }) {
  const { t } = useTranslation();
  return (
    <Card p={0} withBorder>
      <Table.ScrollContainer minWidth={720}>
        <Table verticalSpacing="xs" fz="sm" highlightOnHover>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('stock.changes.number')}</Table.Th>
              <Table.Th>{t('stock.changes.proposedBy')}</Table.Th>
              <Table.Th>{t('common.status')}</Table.Th>
              <Table.Th ta="end">{t('stock.changes.levels')}</Table.Th>
              <Table.Th>{t('stock.changes.decided')}</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((c, i) => (
              <Table.Tr key={c.id}>
                <Table.Td><Anchor {...helpFirst(i, 'inv.changes.first')} component={Link} to={`/inventory/stock-changes/${c.id}`} fw={600} fz="sm">{c.number}</Anchor></Table.Td>
                <Table.Td><Text fz="sm">{c.proposedByName}</Text><Text fz="xs" c="dimmed">{fmtDateTime(c.proposedAt)}</Text></Table.Td>
                <Table.Td><ChangeStatusBadge status={c.status} /></Table.Td>
                <Table.Td ta="end">{c.lineCount}</Table.Td>
                <Table.Td>{c.decidedByName ? <><Text fz="sm">{c.decidedByName}</Text><Text fz="xs" c="dimmed">{fmtDateTime(c.decidedAt)}</Text></> : <Text fz="sm" c="dimmed">—</Text>}</Table.Td>
              </Table.Tr>
            ))}
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={5}><Text c="dimmed" ta="center" py="md">{t('common.noRecords')}</Text></Table.Td></Table.Tr>}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

/** Stock levels › Changes: the list, filtered by status. */
export function StockLevelChanges() {
  const { t } = useTranslation();
  const [status, setStatus] = useState<ChangeStatus | null>(null);
  const [page, setPage] = useState(1);
  const { data, isFetching } = useQuery({
    queryKey: ['stock-changes', 'list', status, page],
    queryFn: () => get<StockChangeList>('/stock-level-changes', { status, page }),
    placeholderData: (prev) => prev,
  });
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / CHANGE_LIST_PAGE));
  return (
    <Stack>
      <Text c="dimmed" fz="sm" maw={760}>{t('stock.changes.hint')}</Text>
      <Select aria-label={t('common.status')} placeholder={t('common.status')} data={CHANGE_STATUSES.map((s) => ({ value: s, label: t(`stock.changes.status.${s}`) }))} value={status} clearable w={{ base: '100%', xs: 220 }}
        onChange={(v) => { setStatus(v as ChangeStatus | null); setPage(1); }} />
      {isFetching && !data && <Group justify="center" py="xl"><Loader size="sm" /></Group>}
      {data && <ChangesList rows={data.rows} />}
      {pages > 1 && <Group justify="center"><Pagination total={pages} value={Math.min(page, pages)} onChange={setPage} /></Group>}
    </Stack>
  );
}

// ---------------------------------------------------------------- The detail

function LineTable({ lines, currency }: { lines: StockChangeLine[]; currency: string }) {
  const { t } = useTranslation();
  return (
    <Card data-help="inv.change.details" p={0} withBorder>
      <Table.ScrollContainer minWidth={1000}>
        <Table verticalSpacing="xs" fz="sm">
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('stock.col.part')}</Table.Th>
              <Table.Th>{t('stock.col.store')}</Table.Th>
              <Table.Th>{t('stock.changes.before')}</Table.Th>
              <Table.Th>{t('stock.changes.after')}</Table.Th>
              <Table.Th ta="end">{t('stock.col.value')}</Table.Th>
              <Table.Th ta="end">{t('stock.col.stockouts')}</Table.Th>
              <Table.Th>{t('stock.changes.result')}</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {lines.map((l) => (
              <Table.Tr key={l.id} data-result={l.result}>
                <Table.Td><Text fw={600} fz="sm">{l.partNumber}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{l.partName}</Text></Table.Td>
                <Table.Td>{l.storeName}</Table.Td>
                <Table.Td>{fourText(l.old)}</Table.Td>
                <Table.Td fw={600}>{fourText(l.new)}</Table.Td>
                <Table.Td ta="end">{t('stock.card.fromTo', { from: fmtPrice(l.valueBefore, currency), to: fmtPrice(l.valueAfter, currency) })}</Table.Td>
                <Table.Td ta="end">{t('stock.card.fromTo', { from: oneDecimal(l.stockoutsBefore), to: oneDecimal(l.stockoutsAfter) })}</Table.Td>
                <Table.Td><Badge variant="light" color={RESULT_TONE[l.result]} style={{ textTransform: 'none' }}>{t(`stock.changes.result_${l.result}`)}</Badge></Table.Td>
              </Table.Tr>
            ))}
            {lines.length === 0 && <Table.Tr><Table.Td colSpan={7}><Text c="dimmed" ta="center" py="md">{t('common.noRecords')}</Text></Table.Td></Table.Tr>}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

function Fact({ label, children }: { label: string; children: React.ReactNode }) {
  return <Stack gap={0}><Text fz="xs" c="dimmed" tt="uppercase" fw={600}>{label}</Text><Text fz="sm" component="div">{children}</Text></Stack>;
}

/**
 * One change as it reads: who proposed it and what they said, who decided it and why, what became of the lines, and (for the right person) Approve,
 * Reject and Withdraw. Approve and reject are hidden from the proposer and from anyone without "Approve stock level changes"; withdraw is the proposer's.
 */
export function ChangeDetailView({ change, meId, can, currency, page, onPage, busy, onApprove, onReject, onWithdraw }: {
  change: StockChange; meId: string | undefined; can: (permission: string) => boolean; currency: string; page: number; onPage: (page: number) => void; busy: boolean;
  onApprove: () => void; onReject: () => void; onWithdraw: () => void;
}) {
  const { t } = useTranslation();
  const a = changeActions(change, meId, can);
  const rows = change.lines.rows;
  const counts = resultCounts(rows);
  const hidden = hiddenLines(change);
  const pages = Math.max(1, Math.ceil(change.lines.total / CHANGE_LINE_PAGE));
  const allOnScreen = rows.length === change.lines.total;
  return (
    <Stack>
      <PageHeader crumbs={[{ label: t('inv.tabs.stock-levels'), to: '/inventory/stock-levels?sub=changes' }, { label: change.number }]} title={<CodeText>{change.number}</CodeText>} badge={<ChangeStatusBadge status={change.status} />}
        subtitle={t('stock.changes.proposedLine', { name: change.proposedByName, date: fmtDateTime(change.proposedAt) })}
        actions={<>
          {a.approve && <Button data-help="inv.change.approve" leftSection={<IconCheck size={16} />} loading={busy} onClick={onApprove}>{t('stock.changes.approve')}</Button>}
          {a.reject && <Button data-help="inv.change.reject" variant="default" leftSection={<IconArrowBackUp size={16} />} disabled={busy} onClick={onReject}>{t('stock.changes.reject')}</Button>}
          {a.withdraw && <Button data-help="inv.change.withdraw" variant="default" leftSection={<IconX size={16} />} loading={busy} onClick={onWithdraw}>{t('stock.changes.withdraw')}</Button>}
        </>} />
      <Group gap="xl" align="flex-start" wrap="wrap">
        <Fact label={t('stock.changes.levels')}>{change.lineCount}</Fact>
        {change.note && <Fact label={t('stock.note')}>{change.note}</Fact>}
        {change.decidedByName && <Fact label={t('stock.changes.decidedBy')}>{change.decidedByName} <Text span fz="xs" c="dimmed">{fmtDateTime(change.decidedAt)}</Text></Fact>}
        {change.rejectReason && <Fact label={t('stock.changes.rejectReason')}>{change.rejectReason}</Fact>}
      </Group>
      {change.status === 'Applied' && allOnScreen && (
        <Alert variant="light" color={counts.SkippedChanged + counts.SkippedGone > 0 ? 'yellow' : 'teal'}>
          <Text fz="sm">{t('stock.changes.totals', { applied: counts.Applied, skipped: counts.SkippedChanged + counts.SkippedGone })}</Text>
        </Alert>
      )}
      {hidden > 0 && <Alert variant="light" color="gray"><Text fz="sm">{t('stock.changes.hidden', { count: hidden })}</Text></Alert>}
      <LineTable lines={rows} currency={currency} />
      {pages > 1 && <Group justify="center"><Pagination total={pages} value={Math.min(page, pages)} onChange={onPage} /></Group>}
    </Stack>
  );
}

/** The change's own page (`/inventory/stock-changes/:id`): the detail with Approve, Reject (asks why) and Withdraw. */
export function StockChangeDetailPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const { me, can } = useAuth();
  const qc = useQueryClient();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const [page, setPage] = useState(1);
  const [rejecting, setRejecting] = useState<string | null>(null);
  const { data, isLoading, error } = useQuery({
    queryKey: ['stock-change', id, page], queryFn: () => get<StockChange>(`/stock-level-changes/${id}`, { page }), placeholderData: (prev) => prev,
  });
  const refresh = () => Promise.all(['stock-change', 'stock-changes', 'stock-levels', 'my-approvals', 'alerts', 'part', 'parts', 'proposal'].map((k) => qc.invalidateQueries({ queryKey: [k] })));
  const act = useMutation({
    mutationFn: (a: { path: 'approve' | 'reject' | 'withdraw'; body?: unknown }) => post(`/stock-level-changes/${id}/${a.path}`, a.body),
    onSuccess: async (_r, a) => { notifySuccess(t(`stock.changes.done_${a.path}`)); setRejecting(null); await refresh(); },
    onError: notifyError,
  });
  if (isLoading) return <Center h={300}><Loader /></Center>;
  if (error || !data) return <Alert color="red">{(error as Error | null)?.message}</Alert>;
  return (
    <>
      <ChangeDetailView change={data} meId={me?.user.id} can={can} currency={currency} page={page} onPage={setPage} busy={act.isPending}
        onApprove={() => act.mutate({ path: 'approve' })} onReject={() => setRejecting('')} onWithdraw={() => act.mutate({ path: 'withdraw' })} />
      <Modal opened={rejecting !== null} onClose={() => setRejecting(null)} title={t('stock.changes.rejectTitle', { number: data.number })}>
        <Textarea autosize minRows={2} data-autofocus maxLength={500} label={t('stock.changes.rejectReason')} value={rejecting ?? ''} onChange={(e) => setRejecting(e.currentTarget.value)} />
        <Group justify="flex-end" mt="md">
          <Button variant="default" onClick={() => setRejecting(null)}>{t('common.cancel')}</Button>
          <Button loading={act.isPending} disabled={!rejecting?.trim()} onClick={() => act.mutate({ path: 'reject', body: { reason: (rejecting ?? '').trim() } })}>{t('stock.changes.reject')}</Button>
        </Group>
      </Modal>
    </>
  );
}
