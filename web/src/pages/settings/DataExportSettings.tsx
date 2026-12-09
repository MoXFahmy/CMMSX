import { Alert, Anchor, Button, Card, Group, Stack, Switch, Text, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { IconDownload } from '@tabler/icons-react';
import { DataTable } from 'mantine-datatable';
import { useTranslation } from 'react-i18next';
import { ApiError, api, get, getBackground, post, put } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import { StatusChip } from '@/components/StatusChip';
import type { Tone } from '@/components/tones';
import { fmtBytes, fmtDateTime, fromNow, notifyError, notifySuccess } from '@/components/utils';

/** One row of `GET /organization-exports` (0.29.4). */
export type OrgExport = {
  id: string; requestedAt: string; requestedBy: string; status: 'Queued' | 'Running' | 'Ready' | 'Failed' | 'Expired';
  size?: number | null; readyAt?: string | null; expiresAt?: string | null; downloadedAt?: string | null; error?: string | null;
};

type LastChanged = { key: string; userName: string | null; timestamp: string };

const TONE: Record<OrgExport['status'], Tone> = { Queued: 'waiting', Running: 'running', Ready: 'done', Failed: 'stopped', Expired: 'neutral' };

/** The server's own title when it sent one (a refusal for people limited to some sites is a 403 whose generic text would hide it). */
const serverWords = (e: unknown): unknown => {
  const title = e instanceof ApiError ? (e.body as { title?: string } | undefined)?.title : undefined;
  return title ? new Error(title) : e;
};

/**
 * Settings › Your data (0.29.4): a full copy of the organization's records and files, for the people who manage settings. It is built in
 * the background; this page follows it and offers the download for 7 days. It keeps working while the subscription is read-only.
 */
export function DataExportSettings() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  // The server refuses a copy to people limited to some sites (403); they are told so here instead of meeting a failed download.
  const limited = useAuth().me?.access?.limited === true;
  const { data, isFetching } = useQuery({
    queryKey: ['organization-exports'],
    queryFn: () => getBackground<OrgExport[]>('/organization-exports'),
    // Follow a copy while it is being prepared.
    refetchInterval: (q) => (q.state.data?.some((x) => x.status === 'Queued' || x.status === 'Running') ? 5_000 : false),
  });
  // The monthly copy (0.30.0): saved the moment it is switched, as the sign-in alerts are. People limited to some sites see only the note above.
  const monthly = useQuery({ queryKey: ['monthly-export'], enabled: !limited, queryFn: () => get<{ on: boolean }>('/settings/data/monthly-export') });
  const { data: last } = useQuery({
    queryKey: ['monthly-export-last-changed'], enabled: !limited,
    queryFn: () => api<LastChanged[]>('/activity/last-changed?entityType=Tenant&keys=data.monthlyExport'),
  });
  const saveMonthly = useMutation({
    mutationFn: (on: boolean) => put<{ on: boolean }>('/settings/data/monthly-export', { on }),
    onSuccess: async () => {
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['monthly-export'] });
      await qc.invalidateQueries({ queryKey: ['monthly-export-last-changed'] });
    },
    onError: (e) => notifyError(serverWords(e)),
  });
  const row = last?.[0];
  const open = (data ?? []).some((x) => x.status === 'Queued' || x.status === 'Running');
  const prepare = useMutation({
    mutationFn: () => post<OrgExport>('/organization-exports'),
    onSuccess: async () => { notifySuccess(t('yourData.started')); await qc.invalidateQueries({ queryKey: ['organization-exports'] }); },
    onError: (e) => notifyError(serverWords(e)),
  });
  return (
    <Card p={0}>
      <Stack p="md" gap="xs">
        <Group justify="space-between" align="flex-start" wrap="wrap">
          <Title order={5}>{t('yourData.title')}</Title>
          {!limited && <Button data-help="settings.your-data.prepare" size="xs" loading={prepare.isPending} disabled={open} onClick={() => prepare.mutate()}>{t('yourData.prepare')}</Button>}
        </Group>
        <Text fz="sm" c="dimmed">{t('yourData.intro')}</Text>
        {limited && <Alert color="yellow" variant="light">{t('yourData.limited')}</Alert>}
        {!limited && monthly.data && (
          <Stack gap={4}>
            <Switch data-help="settings.your-data.monthly" label={t('yourData.monthly')} description={t('yourData.monthlyHint')} disabled={saveMonthly.isPending}
              checked={monthly.data.on} onChange={(e) => saveMonthly.mutate(e.currentTarget.checked)} />
            {row && <Text c="dimmed" fz="xs">{t('yourData.monthlyLastChanged', { name: row.userName ?? '—', when: fromNow(row.timestamp) })}</Text>}
          </Stack>
        )}
      </Stack>
      <DataTable minHeight={120} fetching={isFetching} records={data ?? []} noRecordsText={t('yourData.none')} columns={[
        { accessor: 'requestedAt', title: t('yourData.requestedAt'), render: (x) => fmtDateTime(x.requestedAt) },
        { accessor: 'requestedBy', title: t('yourData.requestedBy'), render: (x) => (x.requestedBy === 'Monthly' ? t('yourData.monthlyBy') : x.requestedBy) },
        { accessor: 'status', title: t('common.status'), render: (x) => <StatusChip tone={TONE[x.status]} label={t(`yourData.status.${x.status}`)} /> },
        { accessor: 'size', title: t('yourData.size'), render: (x) => (x.size ? fmtBytes(x.size) : '—') },
        { accessor: 'expiresAt', title: t('yourData.until'), render: (x) => (x.status === 'Ready' ? fmtDateTime(x.expiresAt) : '—') },
        { accessor: 'actions', title: '', width: 190, render: (x) => (limited ? null : x.status === 'Ready'
          ? <Anchor href={`/api/organization-exports/${x.id}/download`} download={`CMX-data-${x.requestedAt.slice(0, 10)}.zip`} fz="sm"><Group gap={4} wrap="nowrap"><IconDownload size={14} />{t('yourData.download')}</Group></Anchor>
          : x.status === 'Expired' ? <Text fz="xs" c="dimmed">{t('yourData.expired')}</Text>
          : x.status === 'Failed' && x.error ? <Text fz="xs" c="red">{x.error}</Text> : null) },
      ]} />
    </Card>
  );
}
