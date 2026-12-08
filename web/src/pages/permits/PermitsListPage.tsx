import { useMemo, useState } from 'react';
import { Button, Card, Group, Pill, Select, Stack, Text } from '@mantine/core';
import { DatePickerInput } from '@mantine/dates';
import dayjs from 'dayjs';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconLayoutKanban } from '@tabler/icons-react';
import { get } from '@/api/client';
import { PERMIT_STATUSES, type Paged, type PermitRow, type PermitTypeRow } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { CodeText } from '@/components/CodeText';
import { useHierarchy } from '@/components/LocationPicker';
import { PageHeader } from '@/components/PageHeader';
import { StatusChip } from '@/components/StatusChip';
import { pick } from '@/components/bilingual';
import { useOrgTime } from '@/components/zoned';
import { permitTone } from '@/pages/work/safetyTab';
import { endsIn, shownStatus } from './permits';
import { helpFirst } from '@/help/shell/anchor';

const isoDay = (d: string | null) => (d ? dayjs(d).format('YYYY-MM-DD') : null);

/** Permits › Permits (0.40.0): every permit with status, type, site and date filters. The bell links here with "Waiting for me" on. */
export function PermitsListPage() {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const { at: fmtDateTime, zone } = useOrgTime();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const [page, setPage] = useState(1);
  const set = (patch: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
    setParams(next, { replace: true });
    setPage(1);
  };
  const waiting = params.get('waiting') === 'me';
  const query = { status: params.get('status') ?? undefined, typeId: params.get('type') ?? undefined, siteId: params.get('site') ?? undefined, from: params.get('from') ?? undefined,
    to: params.get('to') ?? undefined, waiting: waiting ? 'me' : undefined };
  const { data, isFetching } = useQuery({ queryKey: ['permits', query, page], queryFn: () => get<Paged<PermitRow>>('/permits', { ...query, page }), placeholderData: (p) => p });
  const { data: types } = useQuery({ queryKey: ['permit-types', 'all'], queryFn: () => get<PermitTypeRow[]>('/permit-types') });
  const { data: h } = useHierarchy();
  const now = new Date();
  const range: [string | null, string | null] = [params.get('from'), params.get('to')];
  const columns = useMemo(() => [
    { accessor: 'number', title: t('permits.number'), width: 120, render: (p: PermitRow, i: number) => <Text {...helpFirst(i, 'permit.list.first')} fz="sm" fw={600}><CodeText>{p.number}</CodeText></Text> },
    { accessor: 'typeName', title: t('permits.type'), render: (p: PermitRow) => p.typeName },
    { accessor: 'workOrderNumber', title: t('permits.workOrder'), render: (p: PermitRow) => <Stack gap={0}><Text fz="sm">{p.workOrderNumber}</Text><Text fz="xs" c="dimmed">{p.workOrderTitle}</Text></Stack> },
    { accessor: 'siteName', title: terms.site, render: (p: PermitRow) => p.siteName },
    { accessor: 'holderName', title: t('permits.holder'), render: (p: PermitRow) => p.holderName },
    { accessor: 'status', title: t('common.status'), render: (p: PermitRow) => {
      const shown = shownStatus(p, now);
      return <StatusChip tone={permitTone(shown)} label={t(shown === 'Expired' ? 'safety.wo.expired' : `permitStatus.${shown}`)} />;
    } },
    { accessor: 'validTo', title: t('permits.validUntilShort'), noWrap: true, render: (p: PermitRow) => p.validTo && (p.status === 'Issued' || p.status === 'Suspended')
      ? <Stack gap={0}><Text fz="sm">{fmtDateTime(p.validTo)}</Text>{p.status === 'Issued' && <Text fz="xs" c="dimmed">{endsIn(p.validTo, now, t)}</Text>}</Stack> : '—' },
    { accessor: 'requestedAt', title: t('permits.requestedAt'), noWrap: true, render: (p: PermitRow) => fmtDateTime(p.requestedAt) },
  // eslint-disable-next-line react-hooks/exhaustive-deps
  ], [t, terms, data, zone]);
  return (
    <>
      <PageHeader title={t('permits.title')} subtitle={t('permits.subtitle')}
        actions={<Button data-help="permit.list.board" variant="default" component={Link} to="/permits/board" leftSection={<IconLayoutKanban size={16} />}>{t('permits.boardLink')}</Button>} />
      <Card p={0}>
        <Group data-help="permit.list.filters" p="md" gap="xs" wrap="wrap">
          <Select placeholder={t('common.status')} clearable w={170} data={[{ value: 'live', label: t('permits.live') }, ...PERMIT_STATUSES.map((s) => ({ value: s, label: t(`permitStatus.${s}`) }))]}
            value={params.get('status')} onChange={(v) => set({ status: v })} />
          <Select placeholder={t('permits.type')} clearable searchable w={200} data={(types ?? []).map((x) => ({ value: x.id, label: `${x.code} · ${pick(x.name, x.nameAr)}` }))}
            value={params.get('type')} onChange={(v) => set({ type: v })} />
          <Select placeholder={terms.site} clearable w={180} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={params.get('site')} onChange={(v) => set({ site: v })} />
          <DatePickerInput type="range" allowSingleDateInRange clearable w={240} placeholder={t('permits.dates')} valueFormat="DD MMM YYYY" value={range}
            onChange={(v) => set({ from: isoDay(v[0]), to: isoDay(v[1] ?? v[0]) })} />
        </Group>
        {waiting && (
          <Group px="md" pb="sm" gap={6}>
            <Pill size="md" className="cmx-filter-chip" withRemoveButton removeButtonProps={{ 'aria-label': t('list.removeFilter', { name: t('permits.waitingForMe') }) }} onRemove={() => set({ waiting: null })}>
              {t('permits.waitingForMe')}
            </Pill>
          </Group>
        )}
        <DataTable<PermitRow> minHeight={220} withTableBorder={false} striped highlightOnHover verticalSpacing="xs" fetching={isFetching} records={data?.items ?? []}
          noRecordsText={t('permits.none')} totalRecords={data?.total ?? 0} recordsPerPage={50} page={page} onPageChange={setPage}
          rowClassName={() => 'clickable-row'} onRowClick={({ record }) => navigate(`/permits/${record.id}`)} columns={columns} />
      </Card>
    </>
  );
}
