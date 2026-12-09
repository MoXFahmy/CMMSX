import { useState } from 'react';
import { Alert, Badge, Button, Group, Loader, Modal, Stack, Text } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError, get, getBackground, post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { helpFirst } from '@/help/shell/anchor';
import type { FmeaProposalDetail, FmeaProposalRow, FmeaProposalStatus } from '@/api/types';
import { fmtDateTime, notifyError } from '@/components/utils';
import { DraftReview } from './DraftReview';
import { ManualReview } from './ManualReview';
import { pollEvery, refusalError, showRetry } from './fmea';

const STATUS_COLOR: Record<FmeaProposalStatus, string> = { Queued: 'gray', Reading: 'blue', Ready: 'green', Failed: 'red', Closed: 'gray' };

/**
 * A category's proposals (or one manual's readings), newest first. While any is Queued or Reading the list asks again every few seconds (a timer's read,
 * not the person's, so the idle limit still applies), and stops when none is.
 */
export function useProposals(params: { categoryId?: string; attachmentId?: string }, enabled = true) {
  const qc = useQueryClient();
  const key = ['fmea-proposals', params.categoryId ?? null, params.attachmentId ?? null];
  return useQuery({
    queryKey: key, enabled,
    queryFn: () => (qc.getQueryData(key) ? getBackground : get)<FmeaProposalRow[]>('/failure-modes/proposals', params),
    refetchInterval: (q) => pollEvery(q.state.data),
  });
}

/** What a proposal's add, dismiss, retry or start changes: the lists, the modes, the templates and what AI has left this month. */
export function useRefreshProposals() {
  const qc = useQueryClient();
  return () => Promise.all(['fmea-proposals', 'fmea-proposal', 'fmea-modes', 'fmea-categories', 'fmea-mode', 'pm-tasks', 'ai-status'].map((k) => qc.invalidateQueries({ queryKey: [k] })));
}

/** One proposal as a row: kind and file, status, who and when, the error, how many rows are open, added and dismissed, and its buttons. */
/** Each proposal with its position among the Ready ones (the only rows with a Review button); others get 1. */
export function withReadyIndex(rows: FmeaProposalRow[] | undefined, start = 0): [FmeaProposalRow, number][] | undefined {
  let n = start;
  return rows?.map((r) => [r, r.status === 'Ready' ? n++ : 1]);
}

export function ProposalRow({ row, canManage, showFile = true, onReview, index }: { index: number; row: FmeaProposalRow; canManage: boolean; showFile?: boolean; onReview: (id: string) => void }) {
  const { t } = useTranslation();
  const refresh = useRefreshProposals();
  const retry = async () => {
    try { await post(`/failure-modes/proposals/${row.id}/retry`); } catch (err) { notifyError(err); } finally { await refresh(); }
  };
  return (
    <Group justify="space-between" align="flex-start" wrap="nowrap" p="xs" gap="sm" style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 8 }}>
      <Stack gap={2} style={{ minWidth: 0, flex: 1 }}>
        <Group gap="xs" wrap="wrap">
          <Text fw={600} fz="sm">{t(row.kind === 'Draft' ? 'fmea.proposals.draft' : 'fmea.proposals.reading')}{showFile && row.fileName ? ` · ${row.fileName}` : ''}</Text>
          <Badge color={STATUS_COLOR[row.status]} variant="light">{t(`fmea.proposals.status.${row.status}`)}</Badge>
          {row.status === 'Ready' && <Text fz="xs" c="dimmed">{t('fmea.proposals.counts', { open: row.open, added: row.added, dismissed: row.dismissed })}</Text>}
        </Group>
        <Text fz="xs" c="dimmed">{row.requestedByName} · {fmtDateTime(row.createdAt)}</Text>
        {row.error && <Text fz="sm" c="red">{row.error}</Text>}
        {(row.status === 'Queued' || row.status === 'Reading') && <Group gap={6}><Loader size={12} /><Text fz="xs" c="dimmed">{t(row.status === 'Queued' ? 'fmea.proposals.waiting' : 'fmea.proposals.working')}</Text></Group>}
      </Stack>
      <Group gap="xs" wrap="nowrap">
        {showRetry(row, canManage) && <Button size="compact-sm" variant="light" onClick={() => void retry()}>{t('fmea.proposals.tryAgain')}</Button>}
        {row.status === 'Ready' && <Button {...helpFirst(index, 'fmea.proposals.review')} size="compact-sm" onClick={() => onReview(row.id)}>{t('fmea.proposals.review')}</Button>}
      </Group>
    </Group>
  );
}

/** The Proposals tab: the AI's drafts and manual readings of this category, newest first. A Ready one opens its review. */
export function ProposalsTab({ categoryId }: { categoryId: string }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { data, isLoading, isError } = useProposals({ categoryId });
  const [reviewing, setReviewing] = useState<string | null>(null);
  return (
    <Stack gap="sm">
      <Text fz="sm" c="dimmed">{t('fmea.proposals.hint')}</Text>
      {isLoading && <Loader size="sm" />}
      {isError && <Text c="red">{t('fmea.loadFailed')}</Text>}
      {data && data.length === 0 && <Text c="dimmed">{t('fmea.proposals.none')}</Text>}
      {withReadyIndex(data)?.map(([r, ri]) => <ProposalRow key={r.id} index={ri} row={r} canManage={can(P.fmeaManage)} onReview={setReviewing} />)}
      {reviewing && <ProposalReview id={reviewing} onClose={() => setReviewing(null)} />}
    </Stack>
  );
}

/**
 * A proposal's review in a window: the draft's modes or the manual's templates, chosen by its kind. Each add or dismiss reloads it; a 409 (it was
 * already handled) shows the server's message and reloads the proposal. A refused batch shows the server's own reasons (a clashing code, a removed
 * cause code, a limit), not the generic "validation errors" title.
 */
export function ProposalReview({ id, onClose }: { id: string; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const refresh = useRefreshProposals();
  const { data, isLoading, isError, refetch } = useQuery({ queryKey: ['fmea-proposal', id], queryFn: () => get<FmeaProposalDetail>(`/failure-modes/proposals/${id}`), gcTime: 0 });
  const act = async (run: () => Promise<unknown>) => {
    try { await run(); return true; } catch (err) {
      notifyError(refusalError(err));
      if (err instanceof ApiError && err.status === 409) void refetch();
      return false;
    } finally { await refresh(); }
  };
  return (
    <Modal opened onClose={onClose} size="xl" closeOnClickOutside={false}
      title={data ? t(data.kind === 'Draft' ? 'fmea.draftReview.title' : 'fmea.manualReview.title', { file: data.fileName ?? t('fmea.manuals.deletedFile') }) : t('fmea.proposals.review')}>
      {isLoading && <Loader size="sm" />}
      {isError && <Text c="red">{t('fmea.loadFailed')}</Text>}
      {data && data.status !== 'Ready' && <Alert color="gray" variant="light" mb="sm">{t('fmea.proposals.handled')}</Alert>}
      {data && data.kind === 'Draft' && <DraftReview detail={data} canManage={can(P.fmeaManage)} act={act} onClose={onClose} />}
      {data && data.kind === 'Manual' && <ManualReview detail={data} canAdd={can(P.fmeaManage) && can(P.pmManage)} canDismiss={can(P.fmeaManage)} act={act} onClose={onClose} />}
    </Modal>
  );
}
