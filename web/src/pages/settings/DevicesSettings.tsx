import { useEffect, useState } from 'react';
import { Anchor, Badge, Button, Card, Group, Pagination, Select, Stack, Switch, Table, Text, TextInput } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { modals } from '@mantine/modals';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { DeviceRow, Paged } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { ForceOutModal } from '@/components/ForceOutModal';
import { countryName } from '@/components/countryName';
import { fromNow, notifyError, notifySuccess } from '@/components/utils';
import { useOrgTime } from '@/components/zoned';
import { dateLocale } from '@/language';
import { fullTime, gpsCapable, syncHealth, waitingLevel } from './devices';
import { helpFirst } from '@/help/shell/anchor';

const PAGE_SIZE = 50;
const NOT_SYNCED = ['1', '2', '3', '4', '7', '14', '30'];

/** The words a sign-out asks the administrator to confirm. */
export function SignOutConfirmBody() {
  const { t } = useTranslation();
  return <Text fz="sm">{t('phones.signOutConfirm')}</Text>;
}

/** A relative time with the full moment, in the organization's zone, on hover. */
function Ago({ at, zone }: { at: string | null | undefined; zone: string | undefined }) {
  return <span title={at ? fullTime(at, zone, dateLocale()) : undefined}>{fromNow(at)}</span>;
}

/** The list itself: plain props in, markup out (the container below does the loading). */
export function DevicesView({ rows, now, zone, oneSession, onSignOut, onEverywhere }: {
  rows: DeviceRow[]; now: number; zone: string | undefined; oneSession: boolean | undefined;
  onSignOut: (row: DeviceRow) => void; onEverywhere: (row: DeviceRow) => void;
}) {
  const { t, i18n } = useTranslation();
  return (
    <Stack gap="sm">
      {oneSession !== undefined && (
        <Text fz="sm" c="dimmed">
          {t(oneSession ? 'phones.ruleOn' : 'phones.ruleOff')}{' '}
          <Anchor component={Link} to="/settings/security" fz="sm">{t('security.title')}</Anchor>
        </Text>
      )}
      {rows.length === 0 ? <Text fz="sm" c="dimmed">{t('devices.none')}</Text> : (
        <Card data-help="settings.devices.list" p={0}>
          <div style={{ overflowX: 'auto' }}>
            <Table verticalSpacing="xs" highlightOnHover>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>{t('phones.person')}</Table.Th>
                  <Table.Th>{t('phones.device')}</Table.Th>
                  <Table.Th>{t('phones.appVersion')}</Table.Th>
                  <Table.Th>{t('phones.viewVersion')}</Table.Th>
                  <Table.Th>{t('phones.signedIn')}</Table.Th>
                  <Table.Th>{t('phones.lastSeen')}</Table.Th>
                  <Table.Th>{t('phones.lastSync')}</Table.Th>
                  <Table.Th>{t('phones.waiting')}</Table.Th>
                  <Table.Th>{t('phones.notifications')}</Table.Th>
                  <Table.Th>{t('phones.country')}</Table.Th>
                  <Table.Th />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {rows.map((d, i) => {
                  const sync = syncHealth(d.lastSyncAt, now);
                  return (
                    <Table.Tr key={d.id}>
                      <Table.Td><Text fz="sm" fw={500}>{d.personName}</Text>{d.email && <Text fz="xs" c="dimmed">{d.email}</Text>}</Table.Td>
                      <Table.Td>
                        <Text fz="sm">{d.deviceName}</Text>
                        {!gpsCapable(d.appVersion) && <Badge size="sm" variant="light" color="orange" data-testid="no-gps">{t('phones.noGps')}</Badge>}
                      </Table.Td>
                      <Table.Td>{d.appVersion ?? '—'}</Table.Td>
                      <Table.Td>{d.viewVersion ?? '—'}</Table.Td>
                      <Table.Td><Text fz="sm"><Ago at={d.createdAt} zone={zone} /></Text></Table.Td>
                      <Table.Td><Text fz="sm"><Ago at={d.lastSeenAt} zone={zone} /></Text></Table.Td>
                      <Table.Td>
                        {d.lastSyncAt ? <Text fz="sm"><Ago at={d.lastSyncAt} zone={zone} /></Text> : null}
                        {!d.lastSyncAt && <Badge size="sm" variant="light" color="red" data-testid="sync-chip" data-level="red">{t('settings.never')}</Badge>}
                        {d.lastSyncAt && sync.level !== 'ok' && (
                          <Badge size="sm" variant="light" color={sync.level === 'red' ? 'red' : 'orange'} data-testid="sync-chip" data-level={sync.level}>
                            {t('phones.notSyncedDays', { count: sync.days, n: sync.days })}
                          </Badge>
                        )}
                      </Table.Td>
                      <Table.Td>
                        {waitingLevel(d.pendingActions) === 'amber'
                          ? <Badge size="sm" variant="light" color="orange" data-testid="waiting-chip" data-level="amber">{t('phones.waitingChip', { n: d.pendingActions })}</Badge>
                          : '—'}
                      </Table.Td>
                      <Table.Td>{d.push ? t('common.yes') : t('common.no')}</Table.Td>
                      <Table.Td>{countryName(d.country, i18n.language) ?? '—'}</Table.Td>
                      <Table.Td>
                        <Group gap={4} wrap="nowrap">
                          <Button {...helpFirst(i, 'settings.devices.sign-out')} size="compact-xs" variant="default" onClick={() => onSignOut(d)}>{t('devices.signOut')}</Button>
                          <Button size="compact-xs" variant="subtle" color="red" onClick={() => onEverywhere(d)}>{t('forceOut.action')}</Button>
                        </Group>
                      </Table.Td>
                    </Table.Tr>
                  );
                })}
              </Table.Tbody>
            </Table>
          </div>
        </Card>
      )}
    </Stack>
  );
}

/** Settings › Phones and devices: every signed-in phone and browser of the organization, with how its sync is doing. */
export function DevicesSettings() {
  const { t } = useTranslation();
  const { me, can } = useAuth();
  const qc = useQueryClient();
  const { zone } = useOrgTime();
  const [appOnly, setAppOnly] = useState(false);
  const [notSynced, setNotSynced] = useState<string | null>(null);
  const [search, setSearch] = useState('');
  const [term] = useDebouncedValue(search.trim(), 300);
  const [page, setPage] = useState(1);
  const [out, setOut] = useState<{ id: string; fullName: string } | null>(null);
  useEffect(() => { setPage(1); }, [appOnly, notSynced, term]);

  const params = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE) });
  if (appOnly) params.set('appOnly', 'true');
  if (notSynced) params.set('notSyncedDays', notSynced);
  if (term) params.set('search', term);
  const { data } = useQuery({ queryKey: ['devices', 'all', params.toString()], queryFn: () => get<Paged<DeviceRow>>(`/devices?${params}`) });
  const { data: security } = useQuery({ queryKey: ['security-settings'], queryFn: () => get<{ oneSessionPerUser?: boolean }>('/settings/security'), retry: false, enabled: can(P.settingsManage) }); // the rule line needs settings.manage (else a 403 on every visit), so without it the line is simply left out.

  const signOut = useMutation({
    mutationFn: (d: DeviceRow) => post(`/users/${d.userId}/devices/${d.id}/sign-out`),
    onSuccess: async (_r, d) => { notifySuccess(t('devices.signedOut', { name: d.deviceName })); await qc.invalidateQueries({ queryKey: ['devices'] }); },
    onError: notifyError,
  });
  const confirmSignOut = (d: DeviceRow) => modals.openConfirmModal({
    title: t('devices.signOut'), children: <SignOutConfirmBody />, labels: { confirm: t('devices.signOut'), cancel: t('common.cancel') },
    confirmProps: { color: 'red' }, onConfirm: () => signOut.mutate(d),
  });

  const rows = data?.items ?? [];
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / PAGE_SIZE));
  return (
    <Stack maw={1200}>
      <Group align="flex-end" gap="md">
        <TextInput label={t('phones.search')} placeholder={t('phones.search')} value={search} onChange={(e) => setSearch(e.currentTarget.value)} w={260} />
        <Select label={t('phones.lastSync')} placeholder={t('common.all')} clearable w={300} value={notSynced} onChange={setNotSynced}
          data={NOT_SYNCED.map((n) => ({ value: n, label: t('phones.notSynced', { count: Number(n), n }) }))} />
        <Switch label={t('phones.appOnly')} checked={appOnly} onChange={(e) => setAppOnly(e.currentTarget.checked)} mb={6} />
      </Group>
      <DevicesView rows={rows} now={Date.now()} zone={zone} oneSession={security?.oneSessionPerUser}
        onSignOut={confirmSignOut} onEverywhere={(d) => setOut({ id: d.userId, fullName: d.personName })} />
      {pages > 1 && <Pagination value={page} onChange={setPage} total={pages} />}
      <ForceOutModal user={out} self={out?.id === me?.user.id} onClose={() => setOut(null)} />
    </Stack>
  );
}
