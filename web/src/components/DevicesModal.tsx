import { Badge, Button, Group, Modal, Stack, Text } from '@mantine/core';
import type { TFunction } from 'i18next';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError, get, post } from '@/api/client';
import { helpFirst } from '@/help/shell/anchor';
import { countryName } from './countryName';
import { fmtDateTime, fromNow, notifyError, notifySuccess } from './utils';

/** `country`: two letters from the edge when the sign-in began (0.30.0); null when it wasn't known. Never an address. */
type Device = { id: string; deviceName: string; createdAt: string; lastSeenAt: string; current: boolean; country?: string | null };

/**
 * Why the list couldn't be shown (0.9.1-2): the server's own refusal, in the reader's language (a limited administrator asking about someone whose
 * access reaches beyond theirs is told so), not "No devices". Null while there is no error.
 */
export function refusal(error: unknown, t: TFunction): string | null {
  if (!error) return null;
  if (error instanceof ApiError) {
    const title = (error.body as { title?: unknown } | undefined)?.title;
    if (typeof title === 'string' && title) return title; // a 403's own message is a fixed English one; the title is the server's
    if (error.status === 0) return error.message;
  }
  return t('devices.loadFailed');
}

/** Under the hint: the refusal when the list couldn't be shown, else "No devices." for an empty list. */
export function DevicesNote({ error, empty }: { error: unknown; empty: boolean }) {
  const { t } = useTranslation();
  const problem = refusal(error, t);
  if (problem) return <Text fz="sm" c="red" role="alert">{problem}</Text>;
  return empty ? <Text fz="sm" c="dimmed">{t('devices.none')}</Text> : null;
}

/**
 * Signed-in devices. Without `user`: my own (with "sign out all others"); with `user`: an administrator's view of that
 * user's devices. A signed-out device stops working within a minute; changes still queued on it stay on that phone.
 */
export function DevicesModal({ opened, onClose, user }: { opened: boolean; onClose: () => void; user?: { id: string; fullName: string } }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const base = user ? `/users/${user.id}/devices` : '/auth/me/devices';
  const { data, error } = useQuery({ queryKey: ['devices', user?.id ?? 'me'], queryFn: () => get<Device[]>(base), enabled: opened, retry: false });
  const reload = () => qc.invalidateQueries({ queryKey: ['devices', user?.id ?? 'me'] });
  const signOut = async (d: Device) => {
    try { await post(`${base}/${d.id}/sign-out`); notifySuccess(t('devices.signedOut', { name: d.deviceName })); await reload(); } catch (e) { notifyError(e); }
  };
  const signOutOthers = async () => {
    try { await post('/auth/me/devices/sign-out-others'); notifySuccess(t('devices.othersSignedOut')); await reload(); } catch (e) { notifyError(e); }
  };
  const signOutEverywhere = async () => {
    try { await post('/auth/me/devices/sign-out-everywhere'); notifySuccess(t('devices.everywhereSignedOut')); window.dispatchEvent(new Event('cmms:unauthorized')); } catch (e) { notifyError(e); }
  };
  return (
    <Modal opened={opened} onClose={onClose} title={user ? t('devices.titleFor', { name: user.fullName }) : t('devices.title')} size="lg">
      <Stack>
        <Text fz="sm" c="dimmed">{t('devices.hint')}</Text>
        <DevicesNote error={error} empty={(data ?? []).length === 0} />
        {(data ?? []).map((d, i) => (
          <Group key={d.id} {...helpFirst(i, 'account.devices.list')} justify="space-between" wrap="nowrap">
            <div>
              <Group gap={6}><Text fw={600} fz="sm">{d.deviceName}</Text>{d.current && <Badge size="xs" variant="light">{t('devices.thisDevice')}</Badge>}</Group>
              <Text fz="xs" c="dimmed">{t('devices.seen', { last: fromNow(d.lastSeenAt), first: fmtDateTime(d.createdAt) })}</Text>
              {d.country && <Text fz="xs" c="dimmed">{t('devices.country', { country: countryName(d.country, i18n.language) })}</Text>}
            </div>
            {!d.current && <Button size="xs" variant="light" color="red" onClick={() => void signOut(d)}>{t('devices.signOut')}</Button>}
          </Group>
        ))}
        {!user && (data ?? []).some((d) => !d.current) && (
          <Button data-help="account.devices.sign-out-others" variant="default" color="red" onClick={() => void signOutOthers()}>{t('devices.signOutOthers')}</Button>
        )}
        {!user && <Button variant="light" color="red" onClick={() => void signOutEverywhere()}>{t('devices.signOutEverywhere')}</Button>}
      </Stack>
    </Modal>
  );
}
