import { Alert, Button, Group, Modal, Stack, Text, Textarea } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useQuery } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { errorText, type OperatorMe } from './api';
import { ME_KEY, fetchMe, meStaleTime } from './session';

/** Who is signed in (the shell already asked; this reads the same cached answer). */
export function useOperator(): OperatorMe | null {
  return useQuery({ queryKey: ME_KEY, queryFn: fetchMe, staleTime: (q) => meStaleTime(q.state.data), retry: false }).data ?? null;
}

export const done = (message: string) => notifications.show({ color: 'green', message });
export const failed = (e: unknown, title = "That didn't work") => notifications.show({ color: 'red', title, message: errorText(e) });

/** The longest reason the server takes. */
export const REASON_MAX = 500;

/**
 * A confirmation for something that matters: says what will happen, asks for a reason when one is needed, and keeps the server's refusal
 * on screen until the operator closes it or tries again.
 */
export function ConfirmModal({ opened, onClose, title, children, confirmLabel, color = 'red', reasonLabel, onConfirm }: {
  opened: boolean; onClose: () => void; title: string; children: ReactNode; confirmLabel: string; color?: string;
  /** When given, a reason is required (the server wants one) and passed to onConfirm. */
  reasonLabel?: string; onConfirm: (reason: string) => Promise<unknown>;
}) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (opened) { setReason(''); setError(null); } }, [opened]);
  const needsReason = reasonLabel !== undefined;
  const submit = async () => {
    setBusy(true); setError(null);
    try { await onConfirm(reason.trim()); onClose(); }
    catch (e) { setError(errorText(e)); }
    finally { setBusy(false); }
  };
  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title={title} centered>
      <Stack>
        <Text size="sm" component="div">{children}</Text>
        {needsReason && <Textarea label={reasonLabel} required autosize minRows={2} maxLength={REASON_MAX} value={reason} onChange={(e) => setReason(e.currentTarget.value)} data-autofocus />}
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button>
          <Button color={color} onClick={submit} loading={busy} disabled={needsReason && !reason.trim()}>{confirmLabel}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
