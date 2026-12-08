import { Anchor, Badge, Button, Card, Group, Select, SimpleGrid, Stack, Text, Title } from '@mantine/core';
import { IconAlertTriangle, IconList, IconLock } from '@tabler/icons-react';
import { useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { BoardArea, BoardPermit, PermitBoardView } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { useHierarchy } from '@/components/LocationPicker';
import { PageHeader } from '@/components/PageHeader';
import { StatusChip } from '@/components/StatusChip';
import { CodeText } from '@/components/CodeText';
import { permitTone } from '@/pages/work/safetyTab';
import { endsInText, statusColor } from './permits';

/** One live permit on the board: its status, work, holder, time left, locks on, and any other permit relying on one of its points. */
function PermitCard({ p }: { p: BoardPermit }) {
  const { t } = useTranslation();
  // "Expired" is read first: an Issued permit past its end has a negative time left that is never shown.
  const shown = p.expired ? 'Expired' : p.status;
  const showTime = !p.expired && p.status === 'Issued' && p.endsInMinutes !== null;
  return (
    <Card withBorder padding="sm" style={{ borderInlineStartWidth: 4, borderInlineStartColor: `var(--mantine-color-${statusColor(shown)}-6)` }}>
      <Stack gap={6}>
        <Group justify="space-between" wrap="nowrap" align="flex-start">
          <Anchor component={Link} to={`/permits/${p.id}`} fw={600}><CodeText>{p.number}</CodeText></Anchor>
          <StatusChip tone={permitTone(shown)} label={t(shown === 'Expired' ? 'safety.wo.expired' : `permitStatus.${shown}`)} />
        </Group>
        <Text fz="sm" fw={500}>{p.typeName}</Text>
        <Text fz="xs" c="dimmed">
          <Anchor component={Link} to={`/work-orders/${p.workOrderId}`} fz="xs">{p.workOrderNumber}</Anchor>{p.assetName ? ` · ${p.assetName}` : ''}
        </Text>
        <Text fz="xs" c="dimmed">{p.holderCompany ? `${p.holderName} · ${p.holderCompany}` : p.holderName}</Text>
        {showTime && <Text fz="sm" fw={500}>{endsInText(p.endsInMinutes!, t)}</Text>}
        <Group gap={6} wrap="nowrap">
          <IconLock size={14} aria-hidden />
          <Text fz="xs">{p.locksTotal > 0 ? t('permits.board.locks', { count: p.locksTotal, on: p.locksOn }) : t('permits.board.noLocks')}</Text>
        </Group>
        {p.conflicts.map((c) => (
          <Group key={`${c.permitId}-${c.pointCode}`} gap={6} wrap="nowrap" align="flex-start">
            <IconAlertTriangle size={14} color="var(--mantine-color-orange-6)" aria-hidden style={{ flexShrink: 0, marginTop: 2 }} />
            <Text fz="xs" c="orange.8">{t('permits.board.conflict', { number: c.number, point: c.pointCode })}</Text>
          </Group>
        ))}
      </Stack>
    </Card>
  );
}

/** One area of a site and the live permits in it. */
export function AreaBlock({ area }: { area: BoardArea }) {
  return (
    <Stack gap="xs">
      <Group gap="xs"><Title order={5}>{area.name}</Title><Badge variant="light" color="gray" size="sm">{area.permits.length}</Badge></Group>
      <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }}>{area.permits.map((p) => <PermitCard key={p.id} p={p} />)}</SimpleGrid>
    </Stack>
  );
}

/** Permits › Board (0.40.0): the live permits by site and area, read again every minute. */
export function PermitBoardPage() {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const [params, setParams] = useSearchParams();
  const siteId = params.get('site');
  const { data: h } = useHierarchy();
  const { data, isLoading } = useQuery({ queryKey: ['permit-board', siteId], queryFn: () => get<PermitBoardView>('/permits/board', { siteId: siteId ?? undefined }), refetchInterval: 60_000 });
  return (
    <>
      <PageHeader title={t('permits.board.title')} subtitle={t('permits.board.subtitle')}
        actions={<Button data-help="permit.board.list" variant="default" component={Link} to="/permits" leftSection={<IconList size={16} />}>{t('permits.list')}</Button>} />
      <Group mb="md">
        <Select placeholder={terms.site} clearable w={220} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId}
          onChange={(v) => { const next = new URLSearchParams(params); if (v) next.set('site', v); else next.delete('site'); setParams(next, { replace: true }); }} />
      </Group>
      {!isLoading && (data?.sites.length ?? 0) === 0 && <Text c="dimmed">{t('permits.board.none')}</Text>}
      <Stack data-help="permit.board.columns" gap="xl">
        {(data?.sites ?? []).map((s) => (
          <Stack key={s.siteId} gap="md">
            <Title order={4}>{s.siteName}</Title>
            {s.areas.map((a) => <AreaBlock key={a.locationId ?? 'none'} area={a} />)}
          </Stack>
        ))}
      </Stack>
    </>
  );
}
