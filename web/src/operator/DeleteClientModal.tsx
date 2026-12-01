import { Alert, Anchor, Button, Checkbox, Group, Loader, Modal, Stack, Text, Textarea, TextInput } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { OperatorApiError, errorText, operatorApi } from './api';
import { CLIENTS_KEY, DELETIONS_KEY, clientKey, exportReliance, fmtDateTime, isGatewayTimeout, type ClientDetail, type ClientExport, type DeletionRecord } from './clients';
import { DeletionCard } from './DeletionsPage';
import { REASON_MAX } from './ui';

/** The server's refusal copy when there is neither a recent export nor a reason. */
export const EXPORT_FIRST = 'Export the data first, or tick “Delete without an export” and give a reason.';
/** What an Owner is told when the answer never came: the delete may have finished. */
export const DELETE_TIMED_OUT = "The server didn't answer in time. The deletion may still be running or may already have finished. Check the Deletions list before trying again; don't retry from here.";
const RECENT_DAYS = 30;

/** The newest export that finished within the last 30 days (the server makes the final call). */
export function recentExport(exports: ClientExport[], now = Date.now()): ClientExport | null {
  const from = now - RECENT_DAYS * 86_400_000;
  return exports.filter((e) => e.readyAt && Date.parse(e.readyAt) >= from).sort((a, b) => Date.parse(b.readyAt!) - Date.parse(a.readyAt!))[0] ?? null;
}

/** What the Delete button needs: the name typed, and either an export to rely on or the tick plus a reason. */
export function canDelete(client: Pick<ClientDetail, 'name'>, typed: string, hasExport: boolean, skip: boolean, reason: string): boolean {
  if (typed.trim().toLowerCase() !== client.name.trim().toLowerCase()) return false;
  return skip ? reason.trim().length > 0 : hasExport;
}

/** Deletes a stopped client for good: the name typed, an export (or the tick and a reason); afterwards the deletion record and its purge command. */
export function DeleteClientModal({ client, opened, onClose, onDeleted }: { client: ClientDetail; opened: boolean; onClose: () => void; onDeleted?: () => void }) {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const recent = recentExport(client.exports);
  const [typed, setTyped] = useState('');
  const [skip, setSkip] = useState(false);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [timedOut, setTimedOut] = useState(false);
  const [deletionId, setDeletionId] = useState<string | null>(null);
  useEffect(() => { if (opened && !deletionId) { setTyped(''); setSkip(false); setReason(''); setError(null); setTimedOut(false); } }, [opened, deletionId]);

  const record = useQuery({
    queryKey: DELETIONS_KEY, queryFn: () => operatorApi<DeletionRecord[]>('/deletions'), enabled: deletionId != null,
    refetchInterval: (query) => (query.state.data?.find((d) => d.id === deletionId)?.completedAt ? false : 5000), // the deletion runs in the background
  });
  const made = record.data?.find((d) => d.id === deletionId);

  // On Done the deleted client's detail leaves the cache too (not before: this modal is drawn from it), so it can't flash if the page is opened again.
  const finish = () => { onClose(); if (deletionId) { navigate('/operator/deletions', { replace: true }); qc.removeQueries({ queryKey: clientKey(client.id) }); } };
  const run = async () => {
    setBusy(true); setError(null);
    try {
      const res = await operatorApi<{ deletionId: string }>(`/clients/${client.id}`, { method: 'DELETE', json: { confirmName: typed.trim(), skipExportReason: skip ? reason.trim() : null } });
      setDeletionId(res.deletionId);
      onDeleted?.(); // the page stops asking for the client, which is gone
      await qc.invalidateQueries({ queryKey: CLIENTS_KEY });
      await qc.invalidateQueries({ queryKey: DELETIONS_KEY });
    } catch (e) {
      if (isGatewayTimeout(e)) setTimedOut(true);
      else if (e instanceof OperatorApiError && e.status === 409) setError(`${e.message} The client changed while you were deleting it. Reload the page and check its state.`);
      else if (e instanceof OperatorApiError && e.status === 404) setError(`${e.message} It may already be deleted: check the Deletions list.`);
      else setError(errorText(e));
    } finally { setBusy(false); }
  };

  if (deletionId) {
    return (
      <Modal opened={opened} onClose={finish} title={made?.completedAt || !made ? `${client.name} was deleted` : `${client.name} is being deleted`} size="lg" closeOnClickOutside={false}>
        <Stack>
          <Text size="sm">{made && !made.completedAt ? 'The deletion has started and runs in the background; its record shows how far it is.' : 'Every record and file of this client has been removed.'} Its deletion record:</Text>
          {made ? <DeletionCard record={made} canMark /> : record.isLoading ? <Loader size="sm" /> : <Text size="sm">See the <Anchor component={Link} to="/operator/deletions">Deletions list</Anchor> for the record and the Ireland purge command.</Text>}
          <Group justify="flex-end"><Button onClick={finish}>Done</Button></Group>
        </Stack>
      </Modal>
    );
  }

  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title={`Delete ${client.name}`} size="lg" closeOnClickOutside={false}>
      <Stack>
        <Alert color="red" title="This can't be undone">
          Every record and file of this client is removed, its exports included. Download its export first: it goes with the client.
        </Alert>
        {recent ? (
          <Text size="sm">Export ready {fmtDateTime(recent.readyAt)}: the deletion relies on it. {exportReliance(recent)}.</Text>
        ) : (
          <Text size="sm" c="red">{EXPORT_FIRST}</Text>
        )}
        <Checkbox label="Delete without an export" checked={skip} onChange={(e) => setSkip(e.currentTarget.checked)} />
        {skip && <Textarea label="Why delete without an export?" required autosize minRows={2} maxLength={REASON_MAX} value={reason} onChange={(e) => setReason(e.currentTarget.value)} />}
        <TextInput label={`Type the client's name (${client.name}) to confirm`} value={typed} onChange={(e) => setTyped(e.currentTarget.value)} autoComplete="off" data-autofocus />
        {timedOut && <Alert color="orange" role="alert">{DELETE_TIMED_OUT} <Anchor component={Link} to="/operator/deletions">Open the Deletions list</Anchor></Alert>}
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button>
          <Button color="red" loading={busy} disabled={timedOut || !canDelete(client, typed, recent != null, skip, reason)} onClick={run}>Delete client</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
