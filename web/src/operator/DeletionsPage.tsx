import { Alert, Anchor, Button, Card, Group, Loader, Stack, Text, Code } from '@mantine/core';
import { IconCheck, IconCopy } from '@tabler/icons-react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router';
import { PageHeader } from '@/components/PageHeader';
import { operatorApi, errorText } from './api';
import { DELETIONS_KEY, copyText, fmtDate, fmtDateTime, logKey, purgeCommand, type DeletionRecord } from './clients';
import { ConfirmModal, done, useOperator } from './ui';

/** The command line, with a Copy button. Without a clipboard (or when it refuses) the command is selected instead, with how to copy it. */
export function CommandLine({ command }: { command: string }) {
  const [copied, setCopied] = useState(false);
  const [selected, setSelected] = useState(false);
  const text = useRef<HTMLElement>(null);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  useEffect(() => () => clearTimeout(timer.current), []);
  const copy = async () => {
    if (await copyText(command)) { setSelected(false); setCopied(true); clearTimeout(timer.current); timer.current = setTimeout(() => setCopied(false), 2000); return; }
    const range = document.createRange();
    if (text.current) { range.selectNodeContents(text.current); const sel = window.getSelection(); sel?.removeAllRanges(); sel?.addRange(range); }
    setSelected(true);
  };
  return (
    <Stack gap={2}>
      <Group gap="xs" wrap="nowrap" align="center">
        <Code ref={text} block={false} fz="sm" style={{ overflowWrap: 'anywhere' }}>{command}</Code>
        <Button size="compact-xs" variant="default" onClick={() => void copy()} aria-label="Copy the command" leftSection={copied ? <IconCheck size={14} /> : <IconCopy size={14} />}>{copied ? 'Copied' : 'Copy'}</Button>
      </Group>
      {selected && <Text fz="xs" c="dimmed" role="status">Press Ctrl+C (⌘C on a Mac) to copy</Text>}
    </Stack>
  );
}

/** "Deleting… 300 of 1,200 records" while a deletion is still removing records; null once it has completed. */
export const deletionProgress = (r: Pick<DeletionRecord, 'completedAt' | 'rowsTotal' | 'rowsDeleted'>): string | null =>
  r.completedAt ? null : `Deleting… ${r.rowsDeleted.toLocaleString('en-US')} of ${r.rowsTotal.toLocaleString('en-US')} records`;

/** What a deleted client left: the dates its copies are gone by, and where the Ireland file copies stand (with the command to purge them). */
export function DeletionCard({ record, canMark }: { record: DeletionRecord; canMark: boolean }) {
  const qc = useQueryClient();
  const [confirming, setConfirming] = useState(false);
  const purged = record.irelandPurgedAt != null;
  const deleting = deletionProgress(record);
  const counts = Object.entries(record.counts ?? {}).filter(([, n]) => n > 0);
  return (
    <Card withBorder p="md">
      <Stack gap={6}>
        <Group justify="space-between" align="flex-start" wrap="wrap">
          <div>
            <Text fw={600} fz="lg">{record.clientName}</Text>
            <Text c="dimmed" fz="sm">{record.slug} · created {fmtDate(record.clientCreatedAt)} · deleted {fmtDateTime(record.deletedAt)} by {record.deletedBy}</Text>
          </div>
          <Group gap="xs">
            {!deleting && <Button component={Link} to={`/operator/deletions/${record.id}/certificate`} variant="default">Certificate</Button>}
            {canMark && !purged && !deleting && <Button variant="default" onClick={() => setConfirming(true)}>Mark as purged</Button>}
          </Group>
        </Group>
        {deleting && <Alert color="blue" p="xs" role="status">{deleting}</Alert>}
        <Text fz="sm" c="dimmed">Client id: <Code>{record.clientId}</Code></Text>
        {!deleting && <Text fz="sm">Database copies gone by <b>{fmtDate(record.databaseCopiesGoneBy)}</b> · London file versions gone by <b>{fmtDate(record.londonFileVersionsGoneBy)}</b></Text>}
        {record.filesNotDeleted > 0 && <Alert color="orange" p="xs">{record.filesNotDeleted} {record.filesNotDeleted === 1 ? 'file was' : 'files were'} not deleted from storage.</Alert>}
        {deleting ? (
          <Text fz="sm" c="dimmed">The purge command and the Ireland copies' state appear when the deletion has finished.</Text>
        ) : purged ? (
          <Text fz="sm">Ireland file copies: purged {fmtDateTime(record.irelandPurgedAt)}{record.irelandPurgedBy ? ` by ${record.irelandPurgedBy}` : ''}.</Text>
        ) : (
          <Stack gap={4}>
            <Text fz="sm">Ireland file copies: waiting for purge — run:</Text>
            <CommandLine command={purgeCommand(record.clientId)} />
            <Text c="dimmed" fz="xs">Start with a dry run (the script lists what it would remove and changes nothing); adding <Code>--yes</Code> deletes. {canMark ? 'Then press “Mark as purged”.' : 'Then an Owner marks it as done.'}</Text>
          </Stack>
        )}
        <Text fz="sm" c="dimmed">
          {record.exportId ? 'Deleted after an export.' : `Deleted without an export: ${record.skippedExportReason ?? 'no reason recorded'}`}
          {counts.length > 0 && ` Removed: ${counts.map(([k, n]) => `${n} ${k}`).join(', ')}.`}
        </Text>
      </Stack>
      <ConfirmModal opened={confirming} onClose={() => setConfirming(false)} title="Mark Ireland file copies as purged" confirmLabel="Mark as purged" color="blue"
        onConfirm={async () => {
          await operatorApi(`/deletions/${record.id}/ireland-purged`, { method: 'POST', json: {} }); // a refusal is shown once, inline, by the modal
          await Promise.all([qc.invalidateQueries({ queryKey: DELETIONS_KEY }), qc.invalidateQueries({ queryKey: logKey() })]);
          done('Marked as purged.');
        }}>
        Only press this once the AWS administrator has run the purge for {record.clientName} (without the dry run). This records today's date and your name.
      </ConfirmModal>
    </Card>
  );
}

/** The records deleted clients leave, newest first. */
export function DeletionsPage() {
  const me = useOperator();
  const q = useQuery({
    queryKey: DELETIONS_KEY, queryFn: () => operatorApi<DeletionRecord[]>('/deletions'),
    refetchInterval: (query) => (query.state.data?.some((d) => !d.completedAt) ? 5000 : false), // a deletion in progress shows how far it is
  });
  return (
    <>
      <PageHeader title="Deletions" subtitle="What each deleted client left behind, and the Ireland file copies still to purge." />
      {q.isLoading ? <Loader size="sm" /> : q.isError ? <Alert color="red">{errorText(q.error)}</Alert> : (
        <Stack>
          {(q.data ?? []).length === 0 && <Text c="dimmed">No client has been deleted. <Anchor component={Link} to="/operator">Back to Clients</Anchor></Text>}
          {(q.data ?? []).map((r) => <DeletionCard key={r.id} record={r} canMark={me?.role === 'Owner'} />)}
        </Stack>
      )}
    </>
  );
}
