import { useRef, useState } from 'react';
import { Button, Group, Modal, Stack, Text, TextInput } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { api, post } from '@/api/client';
import type { SafetyIsolation } from '@/api/types';
import { SignaturePad, type SignatureHandle } from '@/tech/SignaturePad';
import { notifyError, notifySuccess, notifyWarning } from '@/components/utils';
import { enumLabel } from '@/pages/safety/safety';

export type LockMove = 'apply' | 'verify' | 'remove';

/**
 * One move of a lock on the web (0.40.0): put it on (with its lock number), check it, take it off. The server stamps the real time of the click and
 * the person; a refusal ("Already locked by …", "The check can't be before the lock went on.") shows as the server worded it. After a lock goes on, the
 * other live permits relying on the same point are named.
 */
export function LockDialog({ workOrderId, row, move, onClose, onDone }: { workOrderId: string; row: SafetyIsolation; move: LockMove; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const [number, setNumber] = useState(row.lockNumber ?? '');
  const [busy, setBusy] = useState(false);
  const run = async () => {
    setBusy(true);
    try {
      const r = await post<{ message?: string | null }>(`/work-orders/${workOrderId}/isolations/${row.id}/${move}`, move === 'apply' ? { lockNumber: number.trim() } : undefined);
      notifySuccess(t(`safety.wo.done.${move}`, { code: row.code }));
      if (r?.message) notifyWarning(r.message);
      onClose();
      await onDone();
    } catch (e) { notifyError(e); await onDone(); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={`${t(`safety.wo.move.${move}`)} · ${row.code}`} size="md">
      <Stack gap="sm">
        <Text fz="sm">{row.where}</Text>
        {move === 'apply' && (
          <TextInput label={t('safety.wo.lockNumber')} required data-autofocus maxLength={30} value={number} onChange={(e) => setNumber(e.currentTarget.value)} />
        )}
        {move === 'verify' && <Text fz="sm">{t('safety.wo.checkWith', { method: enumLabel('verify', row.verifyMethod, t) })}</Text>}
        {move === 'remove' && <Text fz="sm">{t('safety.wo.removeSure')}</Text>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button loading={busy} disabled={move === 'apply' && !number.trim()} onClick={() => void run()}>{t(`safety.wo.move.${move}`)}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/**
 * The sign-off of the removed locks (0.40.0): one drawn signature covers every lock that came off and is not yet signed off. The picture goes up with
 * the move; a refused sign-off keeps no picture.
 */
export function SignOffDialog({ workOrderId, rows, onClose, onDone }: { workOrderId: string; rows: SafetyIsolation[]; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const pad = useRef<SignatureHandle>(null);
  const [busy, setBusy] = useState(false);
  const waiting = rows.filter((r) => r.removedAt && !r.signedOffAt);
  const run = async () => {
    const blob = await pad.current?.toBlob();
    if (!blob) { notifyError(new Error(t('safety.wo.signFirst'))); return; }
    setBusy(true);
    try {
      const fd = new FormData();
      fd.set('file', blob, 'signature.png');
      await api(`/work-orders/${workOrderId}/isolations/sign-off`, { method: 'POST', body: fd });
      notifySuccess(t('safety.wo.done.signOff'));
      onClose();
      await onDone();
    } catch (e) { notifyError(e); await onDone(); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={t('safety.wo.signOff')} size="md">
      <Stack gap="sm">
        <Text fz="sm">{t('safety.wo.signOffHint')}</Text>
        <Stack gap={2}>{waiting.map((r) => <Text key={r.id} fz="sm" fw={500}>{r.code} · {r.where}</Text>)}</Stack>
        <SignaturePad ref={pad} label={t('safety.wo.signature')} />
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button loading={busy} onClick={() => void run()}>{t('safety.wo.signOff')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
