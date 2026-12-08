import { useRef, useState } from 'react';
import { Button, Card, Group, Modal, Stack, Text, TextInput, Title } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { StatusChip } from '@/components/StatusChip';
import { CodeText } from '@/components/CodeText';
import { fmtDateTime, notifyError, notifySuccess } from '@/components/utils';
import { lockTone, permitShown, permitTone } from '@/pages/work/safetyTab';
import { SIGN_OFF_FILE } from './outbox';
import { SignaturePad, type SignatureHandle } from './SignaturePad';
import { canApply, canRemoveOf, lockStateOf, nextActionOf, signOffChange, signOffDue } from './safety';
import { useTech } from './useTech';
import { helpFirst } from '@/help/shell/anchor';
import type { TechIsolation, TechJob } from './types';

/** The most a lock number may hold (the server refuses more). */
const MAX_LOCK_NUMBER = 30;

/**
 * The job's permits (read-only) and locks (0.40.0), offline: each lock goes on (asking for its lock number), is checked and taken off with the
 * time it really happened, and after the last removal one signature signs them all off. Buttons need the permission to execute work (`can.lockout`).
 * Nothing shows on a job without permits or locks.
 */
export function SafetySection({ job }: { job: TechJob }) {
  const { t } = useTranslation();
  const { bundle, add } = useTech();
  const can = !!bundle?.can?.lockout;
  const [putting, setPutting] = useState<TechIsolation | null>(null);
  const [number, setNumber] = useState('');
  const [removing, setRemoving] = useState<TechIsolation | null>(null);
  const [signEmpty, setSignEmpty] = useState(true);
  const pad = useRef<SignatureHandle>(null);
  const permits = (job.permits ?? []).filter((p) => p.status !== 'Cancelled');
  const rows = job.isolations ?? [];
  if (permits.length === 0 && rows.length === 0) return null;

  const now = new Date();
  const send = async (type: 'lockout.apply' | 'lockout.verify' | 'lockout.remove', payload: { isolationId: string; lockNumber?: string }) => {
    try { await add({ type, workOrderId: job.id, payload }); notifySuccess(t('techStock.saved')); } catch (e) { notifyError(e); }
  };
  const signOff = async () => {
    try {
      const blob = await pad.current?.toBlob();
      if (!blob) { notifyError(new Error(t('tech.safety.signFirst'))); return; }
      await add(signOffChange(job.id), { blob, fileName: SIGN_OFF_FILE });
      notifySuccess(t('techStock.saved'));
    } catch (e) { notifyError(e); }
  };
  const lockNumber = number.trim();

  return (
    <Card withBorder p="sm" className="tech-safety-section" data-help="tech.safety.section">
      <Stack gap="xs">
        <Title order={6}>{t('tech.safety.title')}</Title>
        {permits.length > 0 && <Text fw={600} fz="sm">{t('tech.safety.permits')}</Text>}
        {permits.map((p, n) => {
          const shown = permitShown({ status: p.status, validTo: p.validTo ?? null }, now);
          return (
            <div key={p.id} {...helpFirst(n, 'tech.safety.permit')}>
              <Group justify="space-between" wrap="nowrap" gap={8}>
                <Text fz="sm" fw={500} style={{ minWidth: 0 }}><CodeText>{p.number}</CodeText>{p.typeName ? ` · ${p.typeName}` : ''}</Text>
                <span {...helpFirst(n, 'tech.safety.permit-status')} style={{ display: 'inline-flex', flexShrink: 0 }}><StatusChip tone={permitTone(shown)} label={shown === 'Expired' ? t('tech.safety.expired') : t(`permitStatus.${shown}`)} /></span>
              </Group>
              {(p.status === 'Issued' || p.status === 'Suspended') && p.validTo && <Text {...helpFirst(n, 'tech.safety.permit-until')} fz="xs" c="dimmed">{t('tech.safety.validUntil', { time: fmtDateTime(p.validTo) })}</Text>}
              {p.holderName && <Text fz="xs" c="dimmed">{t('tech.safety.holder', { name: p.holderName })}</Text>}
            </div>
          );
        })}
        {rows.length > 0 && <Text fw={600} fz="sm">{t('tech.safety.locks')}</Text>}
        {rows.map((i, n) => {
          const state = lockStateOf(i);
          const next = nextActionOf(i);
          return (
            <div key={i.id}>
              <Group justify="space-between" wrap="nowrap" gap={8} align="flex-start">
                <div style={{ minWidth: 0 }}>
                  <Text fz="sm" fw={500}><CodeText>{i.code}</CodeText> · {i.where}</Text>
                  {i.lockNumber && state !== 'planned' && <Text fz="xs" c="dimmed">{t('tech.safety.lockNo', { number: i.lockNumber })}</Text>}
                  {i.verifyMethod && state === 'on' && <Text fz="xs" c="dimmed">{t('tech.safety.checkWith', { method: t(`safety.verify.${i.verifyMethod}`) })}</Text>}
                  {i.appliedAt && <Text fz="xs" c="dimmed">{i.appliedByName ? t('tech.safety.appliedBy', { name: i.appliedByName, time: fmtDateTime(i.appliedAt) }) : t('tech.safety.appliedAt', { time: fmtDateTime(i.appliedAt) })}</Text>}
                  {i.verifiedAt && <Text {...helpFirst(n, 'tech.safety.checked-at')} fz="xs" c="dimmed">{t('tech.safety.checkedAt', { time: fmtDateTime(i.verifiedAt) })}</Text>}
                  {i.removedAt && <Text fz="xs" c="dimmed">{t('tech.safety.removedAt', { time: fmtDateTime(i.removedAt) })}</Text>}
                  {i.signedOffAt && <Text fz="xs" c="dimmed">{t('tech.safety.signedOffAt', { time: fmtDateTime(i.signedOffAt) })}</Text>}
                  {(i.sharedWith?.length ?? 0) > 0 && <Text fz="xs" c="orange">{t('tech.safety.alsoRelies', { numbers: i.sharedWith!.join(', ') })}</Text>}
                </div>
                <span {...helpFirst(n, 'tech.safety.lock-state')} style={{ display: 'inline-flex', flexShrink: 0 }}><StatusChip tone={lockTone(state)} label={t(`tech.safety.state.${state}`)} /></span>
              </Group>
              {can && (
                <Group gap={6} mt={4}>
                  {next === 'apply' && canApply(job, i) && <Button {...helpFirst(n, 'tech.safety.apply')} size="xs" variant="light" onClick={() => { setNumber(''); setPutting(i); }}>{t('tech.safety.apply')}</Button>}
                  {next === 'verify' && <Button {...helpFirst(n, 'tech.safety.verify')} size="xs" variant="light" onClick={() => void send('lockout.verify', { isolationId: i.id })}>{t('tech.safety.verify')}</Button>}
                  {canRemoveOf(i) && <Button {...helpFirst(n, 'tech.safety.remove')} size="xs" variant={next === 'remove' ? 'light' : 'subtle'} color="orange" onClick={() => setRemoving(i)}>{t('tech.safety.remove')}</Button>}
                  {next === null && canApply(job, i) && <Button size="xs" variant="subtle" onClick={() => { setNumber(''); setPutting(i); }}>{t('tech.safety.lockAgain')}</Button>}
                </Group>
              )}
            </div>
          );
        })}
        {can && signOffDue(job) && (
          <Stack gap={6} mt={4}>
            <Text fw={600} fz="sm">{t('tech.safety.signOffTitle')}</Text>
            <div data-help="tech.safety.signature"><SignaturePad ref={pad} label={t('tech.safety.signature')} onChange={setSignEmpty} /></div>
            <Button data-help="tech.safety.sign-off" disabled={signEmpty} onClick={() => void signOff()}>{t('tech.safety.signOff')}</Button>
          </Stack>
        )}
      </Stack>

      <Modal opened={!!putting} onClose={() => setPutting(null)} title={putting ? `${t('tech.safety.apply')} · ${putting.code}` : ''}>
        <Stack>
          <TextInput data-autofocus data-help="tech.safety.lock-number" label={t('tech.safety.lockNumber')} maxLength={MAX_LOCK_NUMBER} value={number} onChange={(e) => setNumber(e.currentTarget.value)} />
          <Button data-help="tech.safety.apply-save" disabled={!lockNumber} onClick={() => { void send('lockout.apply', { isolationId: putting!.id, lockNumber }); setPutting(null); }}>{t('tech.safety.apply')}</Button>
        </Stack>
      </Modal>
      <Modal opened={!!removing} onClose={() => setRemoving(null)} title={removing ? `${t('tech.safety.remove')} · ${removing.code}` : ''}>
        <Stack>
          <Text fz="sm">{t('tech.safety.removeSure')}</Text>
          <Button data-help="tech.safety.remove-save" color="orange" onClick={() => { void send('lockout.remove', { isolationId: removing!.id }); setRemoving(null); }}>{t('tech.safety.remove')}</Button>
        </Stack>
      </Modal>
    </Card>
  );
}
