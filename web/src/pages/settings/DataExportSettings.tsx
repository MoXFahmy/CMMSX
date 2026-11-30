import { Anchor, Button, Card, Group, Stack, Text, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { IconDownload } from '@tabler/icons-react';
import { DataTable } from 'mantine-datatable';
import { useTranslation } from 'react-i18next';
import { ApiError, apiBlob, get, post } from '@/api/client';
import { StatusChip } from '@/components/StatusChip';
import type { Tone } from '@/components/tones';
import { fmtBytes, fmtDateTime, notifyError, notifySuccess } from '@/components/utils';

/** One row of `GET /organization-exports` (0.29.4). */
export type OrgExport = {
  id: string; requestedAt: string; requestedBy: string; status: 'Queued' | 'Running' | 'Ready' | 'Failed' | 'Expired';
  size?: number | null; readyAt?: string | null; expiresAt?: string | null; downloadedAt?: string | null; error?: string | null;
};

const TONE: Record<OrgExport['status'], Tone> = { Queued: 'waiting', Running: 'running', Ready: 'done', Failed: 'stopped', Expired: 'neutral' };

/** The server's own title when it sent one (a refusal for people limited to some sites is a 403 whose generic text would hide it). */
const serverWords = (e: unknown): unknown => {
  const title = e instanceof ApiError ? (e.body as { title?: string } | undefined)?.title : undefined;
  return title ? new Error(title) : e;
};

function saveBlob(blob: Blob, name: string) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob); a.download = name; a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
}

/**
 * Settings › Your data (0.29.4): a full copy of the organization's records and files, for the people who manage settings. It is built in
 * the background; this page follows it and offers the download for 7 days. It keeps working while the subscription is read-only.
 */
export function DataExportSettings() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data, isFetching } = useQuery({
    queryKey: ['organization-exports'],
    queryFn: () => get<OrgExport[]>('/organization-exports'),
    // Follow a copy while it is being prepared.
    refetchInterval: (q) => (q.state.data?.some((x) => x.status === 'Queued' || x.status === 'Running') ? 5_000 : false),
  });
  const open = (data ?? []).some((x) => x.status === 'Queued' || x.status === 'Running');
  const prepare = useMutation({
    mutationFn: () => post<OrgExport>('/organization-exports'),
    onSuccess: async () => { notifySuccess(t('yourData.started')); await qc.invalidateQueries({ queryKey: ['organization-exports'] }); },
    onError: (e) => notifyError(serverWords(e)),
  });
  const download = async (x: OrgExport) => {
    try { saveBlob(await apiBlob(`/organization-exports/${x.id}/download`), `CMX-data-${x.requestedAt.slice(0, 10)}.zip`); await qc.invalidateQueries({ queryKey: ['organization-exports'] }); }
    catch (e) {
      if (e instanceof ApiError && e.status === 410) { notifyError(new Error(t('yourData.expired'))); await qc.invalidateQueries({ queryKey: ['organization-exports'] }); }
      else notifyError(serverWords(e));
    }
  };
  return (
    <Card p={0}>
      <Stack p="md" gap="xs">
        <Group justify="space-between" align="flex-start" wrap="wrap">
          <Title order={5}>{t('yourData.title')}</Title>
          <Button size="xs" loading={prepare.isPending} disabled={open} onClick={() => prepare.mutate()}>{t('yourData.prepare')}</Button>
        </Group>
        <Text fz="sm" c="dimmed">{t('yourData.intro')}</Text>
      </Stack>
      <DataTable minHeight={120} fetching={isFetching} records={data ?? []} noRecordsText={t('yourData.none')} columns={[
        { accessor: 'requestedAt', title: t('yourData.requestedAt'), render: (x) => fmtDateTime(x.requestedAt) },
        { accessor: 'requestedBy', title: t('yourData.requestedBy') },
        { accessor: 'status', title: t('common.status'), render: (x) => <StatusChip tone={TONE[x.status]} label={t(`yourData.status.${x.status}`)} /> },
        { accessor: 'size', title: t('yourData.size'), render: (x) => (x.size ? fmtBytes(x.size) : '—') },
        { accessor: 'expiresAt', title: t('yourData.until'), render: (x) => (x.status === 'Ready' ? fmtDateTime(x.expiresAt) : '—') },
        { accessor: 'actions', title: '', width: 130, render: (x) => (x.status === 'Ready'
          ? <Anchor component="button" type="button" fz="sm" onClick={() => void download(x)}><Group gap={4} wrap="nowrap"><IconDownload size={14} />{t('yourData.download')}</Group></Anchor>
          : x.status === 'Failed' && x.error ? <Text fz="xs" c="red">{x.error}</Text> : null) },
      ]} />
    </Card>
  );
}
