import { useState } from 'react';
import { Button, Checkbox, Group, Modal, Stack, Text } from '@mantine/core';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { notifyError, notifySuccess } from './utils';

/**
 * An administrator ends everything a person has signed in (0.30.0, §6.7): every browser and phone, and any sign-in in progress. Optionally also
 * resets their two-step sign-in (never your own: someone else must) and makes them choose a new password at their next sign-in.
 */
export function ForceOutModal({ user, self, onClose }: { user: { id: string; fullName: string } | null; self: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [reset, setReset] = useState(false);
  const [newPassword, setNewPassword] = useState(false);
  const [busy, setBusy] = useState(false);
  const close = () => { setReset(false); setNewPassword(false); onClose(); };
  const confirm = async () => {
    if (!user) return;
    setBusy(true);
    try {
      await post(`/users/${user.id}/sign-out-everywhere`, { resetTwoStep: reset && !self, mustChangePassword: newPassword });
      notifySuccess(t('forceOut.done', { name: user.fullName }));
      await qc.invalidateQueries({ queryKey: ['devices', user.id] });
      close();
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Modal opened={!!user} onClose={close} title={t('forceOut.title', { name: user?.fullName ?? '' })}>
      <Stack>
        <Text fz="sm" c="dimmed">{t('forceOut.intro')}</Text>
        <Checkbox label={t('forceOut.reset')} description={self ? t('forceOut.resetSelf') : t('forceOut.resetHint')} disabled={self}
          checked={reset && !self} onChange={(e) => setReset(e.currentTarget.checked)} />
        <Checkbox label={t('forceOut.newPassword')} checked={newPassword} onChange={(e) => setNewPassword(e.currentTarget.checked)} />
        <Group justify="flex-end">
          <Button variant="default" onClick={close}>{t('common.cancel')}</Button>
          <Button color="red" loading={busy} onClick={() => void confirm()}>{t('forceOut.confirm')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
