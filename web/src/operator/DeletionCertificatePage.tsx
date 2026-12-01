import { Alert, Button, Card, Center, Code, Group, Loader, Modal, Stack, Table, Text, TextInput, Title } from '@mantine/core';
import { IconMail, IconPrinter } from '@tabler/icons-react';
import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router';
import { PageHeader } from '@/components/PageHeader';
import { verifyLink } from '@/pages/settings/accessReview';
import { operatorApi, errorText } from './api';
import { CERTIFICATE_KEY, countLines, filesText, fmtDateIn, fmtDateTimeIn, looksLikeAddress, statusLine, type DeletionCertificate } from './certificate';
import { fmtDate } from './clients';
import { done, useOperator } from './ui';

/** An Owner types the address now; it is sent to the server once and is not kept (the server blanks it as soon as the e-mail is sent). */
function EmailModal({ id, opened, onClose }: { id: string; opened: boolean; onClose: () => void }) {
  const [to, setTo] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (opened) { setTo(''); setError(null); } }, [opened]);
  const send = async () => {
    setBusy(true); setError(null);
    try { await operatorApi(`/deletions/${id}/certificate/email`, { method: 'POST', json: { to: to.trim() } }); setTo(''); done('The certificate is on its way.'); onClose(); }
    catch (e) { setError(errorText(e)); }
    finally { setBusy(false); }
  };
  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title="E-mail the certificate" centered>
      <Stack>
        <Text size="sm">The address is used for this e-mail only. CWorks doesn't keep it, and it isn't written to the log.</Text>
        <TextInput label="Send to" type="email" autoComplete="off" value={to} onChange={(e) => setTo(e.currentTarget.value)} data-autofocus />
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button>
          <Button onClick={send} loading={busy} disabled={!looksLikeAddress(to)}>Send</Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/**
 * The certificate of a finished client deletion (0.30.0), to print (the browser's Save as PDF) or e-mail (Owners): who and when, what was removed, where each copy
 * stands, and the code with the link that confirms it. It is provisional until the Ireland purge is marked. The console's frame and buttons don't print.
 */
export function DeletionCertificatePage() {
  const { id = '' } = useParams();
  const me = useOperator();
  const q = useQuery({ queryKey: CERTIFICATE_KEY(id), queryFn: () => operatorApi<DeletionCertificate>(`/deletions/${id}/certificate`), retry: false });
  const [emailing, setEmailing] = useState(false);
  const title = useRef('');
  useEffect(() => {
    if (!q.data) return;
    title.current = document.title;
    document.title = `Certificate of deletion ${q.data.clientName}`;
    return () => { document.title = title.current; };
  }, [q.data]);
  if (q.isLoading) return <Center h={300}><Loader /></Center>;
  if (q.isError || !q.data) return (
    <Stack>
      <Alert color="red">{errorText(q.error)}</Alert>
      <Button component={Link} to="/operator/deletions" variant="default" w="fit-content">Back to Deletions</Button>
    </Stack>
  );
  const c = q.data;
  const owner = me?.role === 'Owner';
  const rows: [string, string][] = [
    ['Client', c.clientName], ['Client id', c.clientId], ['Created', fmtDateIn(c.createdAt, c.timeZone)], ['Deleted', fmtDateTimeIn(c.deletedAt, c.timeZone)], ['Deleted by', c.deletedBy],
    ['Export', c.exportUsed ? 'An export was made before the deletion.' : `No export: ${c.skippedExportReason ?? 'no reason recorded'}`],
    ['London files erased', c.londonFilesErasedAt && c.filesNotDeleted === 0 ? fmtDateTimeIn(c.londonFilesErasedAt, c.timeZone) : filesText(c.filesNotDeleted)], ['London old versions gone by', fmtDate(c.londonVersionsGoneBy)],
    ['File copies in Ireland purged', c.irelandPurgedAt ? fmtDateTimeIn(c.irelandPurgedAt, c.timeZone) : 'Not yet'], ['Database backups gone by', fmtDate(c.databaseCopiesGoneBy)],
  ];
  const removed = countLines(c.counts);
  return (
    <>
      <div className="no-print">
        <PageHeader title="Certificate of deletion" subtitle={`${c.clientName} · ${c.final ? 'final' : 'provisional'}`}
          actions={(
            <>
              {owner && <Button variant="default" leftSection={<IconMail size={16} />} onClick={() => setEmailing(true)}>E-mail it</Button>}
              <Button leftSection={<IconPrinter size={16} />} onClick={() => window.print()}>Print or save as PDF</Button>
            </>
          )} />
      </div>
      <Card withBorder p="lg" maw={760}>
        <Stack gap="md">
          <Title order={2}>Certificate of deletion</Title>
          <Alert color={c.final ? 'green' : 'orange'} p="xs" role="status">{statusLine(c)}</Alert>
          <Table withRowBorders={false} w="auto"><Table.Tbody>{rows.map(([k, v]) => (
            <Table.Tr key={k}><Table.Td c="dimmed" pe="lg" valign="top">{k}</Table.Td><Table.Td fw={500} style={{ overflowWrap: 'anywhere' }}>{v}</Table.Td></Table.Tr>))}</Table.Tbody></Table>
          <div>
            <Text fz="sm" c="dimmed">Records removed</Text>
            <Text fz="sm">{removed.length === 0 ? 'None' : removed.map((r) => `${r.count.toLocaleString('en-US')} ${r.kind}`).join(', ')}</Text>
          </div>
          <div style={{ borderTop: '1px solid var(--mantine-color-gray-4)', paddingTop: 8 }}>
            <Text fz="xs" c="dimmed">Verification code</Text>
            <Code fz="sm">{c.code}</Code>
            <Text fz="xs" c="dimmed" mt={6}>Anyone can confirm this certificate at</Text>
            <Text fz="xs" ff="monospace" dir="ltr" style={{ overflowWrap: 'anywhere' }}>{verifyLink(c.code, window.location.origin)}</Text>
          </div>
        </Stack>
      </Card>
      {owner && <EmailModal id={id} opened={emailing} onClose={() => setEmailing(false)} />}
    </>
  );
}
