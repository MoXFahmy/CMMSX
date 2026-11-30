import { Alert, Anchor, Button, Card, FileButton, Group, Loader, Modal, Progress, Stack, Table, Text } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import type { ImportJob } from '@/api/types';
import { StatusChip } from '@/components/StatusChip';
import { errorText, operatorApi } from './api';
import { uploadBackup } from './backupUpload';
import { CLIENTS_KEY, clientKey, fmtDate, logKey } from './clients';
import {
  GO_LIVE_ASK, POLL_MS, backupLine, checkLine, countRows, dataImportKey, dataImportPath, duration, importBlocker, isOpen, jobLine, shortAt, warningsFile, warningsShown,
  type DataImportView, type LegacyJob, type LegacyJobDetail,
} from './dataImport';
import { ConfirmModal, done, failed } from './ui';

/** The most a backup may weigh (the server's own limit): 15 GB. */
const MAX_BACKUP_BYTES = 16_106_127_360;
const finished = (j: Pick<LegacyJob, 'status'>) => j.status === 'Done' || j.status === 'Failed' || j.status === 'Stopped';
const kindWord = (j: Pick<LegacyJob, 'kind'>) => (j.kind === 'Check' ? '4CSQL check' : '4CSQL import');
const mbText = (mb: number | null) => (mb == null ? '—' : mb >= 1024 ? `${Math.round((mb / 1024) * 10) / 10} GB` : `${mb} MB`);

/** Saves text as a .txt file through the browser (the report's warnings, all of them). */
function downloadText(name: string, text: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
  const a = document.createElement('a');
  a.href = url; a.download = name; document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** A check's or import's report: counts, the first 200 warnings (all of them in a .txt), the 4CSQL version, the time it took and the size it measured. */
function ReportModal({ clientId, jobId, onClose }: { clientId: string; jobId: string | null; onClose: () => void }) {
  const q = useQuery({ enabled: jobId != null, queryKey: ['operator', 'data-import-job', clientId, jobId], queryFn: () => operatorApi<LegacyJobDetail>(dataImportPath(clientId, `/jobs/${jobId}`)) });
  const job = q.data;
  const report = job?.report ?? null;
  return (
    <Modal opened={jobId != null} onClose={onClose} title={job ? `${kindWord(job)} report` : 'Report'} size="lg">
      {q.isLoading ? <Loader size="sm" /> : q.isError ? <Alert color="red" role="alert">{errorText(q.error)}</Alert> : job && (
        <Stack gap="sm">
          <Text fz="sm">{jobLine(job, new Date())}</Text>
          {job.error && <Alert color="red" role="alert">{job.error}</Alert>}
          {report ? (
            <>
              <Table verticalSpacing={4} fz="sm">
                <Table.Thead><Table.Tr><Table.Th>Kind</Table.Th><Table.Th ta="end">Created</Table.Th><Table.Th ta="end">Updated</Table.Th></Table.Tr></Table.Thead>
                <Table.Tbody>
                  {countRows(report.counts).map((r) => <Table.Tr key={r.kind}><Table.Td>{r.kind}</Table.Td><Table.Td ta="end">{r.created.toLocaleString('en-US')}</Table.Td><Table.Td ta="end">{r.updated.toLocaleString('en-US')}</Table.Td></Table.Tr>)}
                </Table.Tbody>
              </Table>
              <Text fz="sm">4CSQL version: {report.legacyVersion ?? 'not stated'} · took {duration(report.seconds)} · measured {mbText(job.measuredMb)}</Text>
              <div>
                <Group justify="space-between" mb={4}>
                  <Text fw={600} fz="sm">Warnings ({report.warnings.length.toLocaleString('en-US')})</Text>
                  {report.warnings.length > 0 && <Button size="compact-xs" variant="default" onClick={() => downloadText(`4csql-${job.kind.toLowerCase()}-warnings.txt`, warningsFile(report.warnings))}>Download all (.txt)</Button>}
                </Group>
                {report.warnings.length === 0 ? <Text c="dimmed" fz="sm">None.</Text> : (
                  <Stack gap={2} mah={280} style={{ overflowY: 'auto' }}>
                    {warningsShown(report.warnings).map((w, i) => <Text key={i} fz="xs" style={{ overflowWrap: 'anywhere' }}>{w}</Text>)}
                    {report.warnings.length > 200 && <Text c="dimmed" fz="xs">The first 200 are shown; “Download all” has every one.</Text>}
                  </Stack>
                )}
              </div>
            </>
          ) : !job.error && <Text c="dimmed" fz="sm">No report yet.</Text>}
        </Stack>
      )}
    </Modal>
  );
}

/** The Excel workbook's run as it stands: queued, running (sheet and rows), or its result, with the problems workbook when there were problems. */
function ExcelRun({ clientId, jobId }: { clientId: string; jobId: string }) {
  const q = useQuery({
    queryKey: ['operator', 'excel-job', clientId, jobId], queryFn: () => operatorApi<ImportJob>(dataImportPath(clientId, `/excel/jobs/${jobId}`)),
    refetchInterval: (query) => (query.state.data && (query.state.data.status === 'Done' || query.state.data.status === 'Failed') ? false : POLL_MS),
  });
  const j = q.data;
  if (q.isError) return <Text c="red" fz="sm" role="alert">{errorText(q.error)}</Text>;
  if (!j) return <Loader size="xs" />;
  const sheets = j.result?.sheets ?? [];
  const sum = (k: 'new' | 'changed' | 'problems') => sheets.reduce((n, s) => n + s[k], 0);
  const what = `${j.save ? 'Import' : 'Check'} of ${j.fileName}`;
  const problems = sum('problems');
  return (
    <Group gap="xs" wrap="wrap" role="status">
      {(j.status === 'Queued' || j.status === 'Running') && <Loader size={12} />}
      <Text fz="sm">
        {what}: {j.status === 'Queued' ? `waiting${j.waitingBehind > 0 ? ` behind ${j.waitingBehind}` : ''}`
          : j.status === 'Running' ? `running${j.sheet ? ` · ${j.sheet}` : ''}${j.rowsTotal > 0 ? ` · ${j.rowsDone.toLocaleString('en-US')} of ${j.rowsTotal.toLocaleString('en-US')} rows` : ''}`
          : j.status === 'Failed' ? `failed. ${j.error ?? ''}`
          : `${j.save && j.result?.saved ? 'imported' : 'checked'} · ${sum('new')} new · ${sum('changed')} changed · ${problems} ${problems === 1 ? 'problem' : 'problems'}${j.result?.stopped ? ` · ${j.result.stopped}` : ''}`}
      </Text>
      {j.status === 'Done' && problems > 0 && <Anchor fz="sm" href={`/api/operator/clients/${clientId}/data-import/excel/jobs/${jobId}/problems`} download>Download the problems workbook</Anchor>}
    </Group>
  );
}

/**
 * The Data import section as it stands for one view of the server: the backup and its check, Import, the Excel workbook, the history, Go live.
 * Owners act; Support sees the same progress and reports and has no buttons. `onChanged` refreshes the page after anything that changed it.
 */
export function DataImportBody({ clientId, clientName, view, owner, onChanged }: { clientId: string; clientName: string; view: DataImportView; owner: boolean; onChanged: () => Promise<unknown> }) {
  const tz = view.nightTimeZone;
  const open = view.jobs.find(isOpen);
  const blocker = importBlocker(view);
  const ready = view.backup?.status === 'Ready';
  const [upload, setUpload] = useState<{ name: string; progress: number } | null>(null);
  const cancel = useRef<AbortController | null>(null);
  // Chrome fires no change when the same file is picked again, so each picker is cleared as soon as its file is read (a retry with the same file works).
  const resetBak = useRef<() => void>(null);
  const resetCheck = useRef<() => void>(null);
  const resetImport = useRef<() => void>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [report, setReport] = useState<string | null>(null);
  const [stopping, setStopping] = useState<LegacyJob | null>(null);
  const [removing, setRemoving] = useState(false);
  const [goingLive, setGoingLive] = useState(false);
  const [excelJob, setExcelJob] = useState<string | null>(null);
  const [workbook, setWorkbook] = useState<File | null>(null);

  const act = async (name: string, run: () => Promise<unknown>, ok?: string) => {
    setBusy(name);
    try { await run(); await onChanged(); if (ok) done(ok); } catch (e) { failed(e); } finally { setBusy(null); }
  };

  const send = async (file: File | null) => {
    if (!file) return;
    if (!/\.bak$/i.test(file.name) || file.size <= 0 || file.size > MAX_BACKUP_BYTES) { failed(new Error('Choose a SQL Server backup (.bak) of up to 15 GB.'), "That file can't be uploaded"); return; }
    const ctrl = new AbortController(); cancel.current = ctrl;
    setUpload({ name: file.name, progress: 0 });
    try {
      await uploadBackup(file, clientId, { onProgress: (progress) => setUpload({ name: file.name, progress }), signal: ctrl.signal });
      await onChanged(); done(`${file.name} is uploaded. Check it next.`);
    } catch (e) { if (!(e instanceof DOMException && e.name === 'AbortError')) failed(e, 'The upload stopped'); else await onChanged(); }
    finally { setUpload(null); cancel.current = null; }
  };

  const sendWorkbook = async (file: File, save: boolean) => {
    const form = new FormData(); form.append('file', file);
    const r = await operatorApi<{ id: string }>(dataImportPath(clientId, `/excel/${save ? 'run' : 'check'}`), { method: 'POST', form });
    setExcelJob(r.id);
    done(save ? 'The workbook import has started.' : 'The workbook check has started.');
  };

  const uploading = upload != null;
  // Nothing new starts while a 4CSQL check or import is waiting or running, or a backup is uploading: neither the backup's buttons nor the workbook's.
  const can = owner && !open && !uploading;
  const largeCheck = (view.lastCheck?.measuredMb ?? 0) > view.largeMb;

  return (
    <Card withBorder p="md">
      <Group justify="space-between" align="flex-start" mb="sm" wrap="wrap">
        <Group gap="sm"><Text fw={600}>Data import</Text>
          {view.setupSince && <StatusChip tone="waiting" label={`Being set up since ${fmtDate(view.setupSince)}`} />}
          {!view.setupSince && view.wentLiveAt && <StatusChip tone="done" label={`Went live ${fmtDate(view.wentLiveAt)}`} />}
        </Group>
        {owner && view.setupSince && <Button size="compact-sm" onClick={() => setGoingLive(true)} disabled={!!open} title={open ? 'Wait for the running import to finish first.' : undefined}>Go live</Button>}
      </Group>

      <Stack gap="md">
        <Stack gap={6}>
          <Text fw={600} fz="sm">Move from 4CSQL</Text>
          <Group gap="xs" wrap="wrap" align="center">
            <Text fz="sm" w={64} c="dimmed">Backup</Text>
            <Text fz="sm" style={{ flex: 1, minWidth: 220, overflowWrap: 'anywhere' }}>{view.backup ? backupLine(view.backup, tz) : 'No backup uploaded.'}</Text>
            {owner && (
              <Group gap="xs">
                <FileButton resetRef={resetBak} onChange={(f) => { resetBak.current?.(); void send(f); }} accept=".bak">{(props) => <Button {...props} size="compact-sm" variant="default" disabled={!can}>{view.backup ? 'Upload another' : 'Upload backup'}</Button>}</FileButton>
                {view.backup && <Button size="compact-sm" variant="default" color="red" disabled={!can} onClick={() => setRemoving(true)}>Remove now</Button>}
              </Group>
            )}
          </Group>
          {upload && (
            <Group gap="sm" wrap="nowrap" role="status">
              <Progress value={upload.progress * 100} style={{ flex: 1 }} aria-label={`Uploading ${upload.name}`} />
              <Text fz="xs" w={44} ta="end">{Math.round(upload.progress * 100)}%</Text>
              <Button size="compact-xs" variant="default" onClick={() => cancel.current?.abort()}>Cancel</Button>
            </Group>
          )}
          {view.backup && (
            <Group gap="xs" wrap="wrap" align="center">
              <Text fz="sm" w={64} c="dimmed">Check</Text>
              <Text fz="sm" style={{ flex: 1, minWidth: 220, overflowWrap: 'anywhere' }}>{ready ? checkLine(view) : 'Waiting for the upload to finish.'}</Text>
              <Group gap="xs">
                {view.lastCheck && finished(view.lastCheck) && <Button size="compact-sm" variant="default" onClick={() => setReport(view.lastCheck!.id)}>Report</Button>}
                {owner && ready && <Button size="compact-sm" variant="default" loading={busy === 'check'} disabled={!can} onClick={() => void act('check', () => operatorApi(dataImportPath(clientId, '/check'), { method: 'POST', json: {} }))}>{view.lastCheck ? 'Check again' : 'Check this backup'}</Button>}
              </Group>
            </Group>
          )}
          {owner && (
            <Group gap="sm" wrap="wrap" align="center" ms={{ sm: 72 }}>
              <Button size="compact-md" loading={busy === 'import'} disabled={!!blocker || !can} onClick={() => void act('import', () => operatorApi(dataImportPath(clientId, '/import'), { method: 'POST', json: {} }), 'The import is queued.')}>Import into {clientName}</Button>
              {blocker ? <Text fz="sm" c="dimmed" role="status">{blocker}</Text>
                : largeCheck ? <Text fz="sm" c="dimmed" role="status">Large import: waits for the night window, {view.nightStart}–{view.nightEnd} ({tz.replace('_', ' ')}).</Text> : null}
            </Group>
          )}
          {open && (
            <Group gap="xs" wrap="nowrap" role="status" ms={{ sm: 72 }}>
              <Loader size={12} />
              <Text fz="sm" style={{ flex: 1 }}>{kindWord(open)}: {jobLine(open, new Date(), tz)}</Text>
              {owner && open.status !== 'Stopping' && <Button size="compact-xs" color="red" variant="light" onClick={() => setStopping(open)}>Stop</Button>}
            </Group>
          )}
        </Stack>

        {owner && (
          <Stack gap={6}>
            <Text fw={600} fz="sm">Excel workbook</Text>
            <Group gap="xs" wrap="wrap">
              <Button component="a" href={`/api/operator/clients/${clientId}/data-import/excel/template`} download size="compact-sm" variant="default">Download template</Button>
              <FileButton resetRef={resetCheck} onChange={(f) => { resetCheck.current?.(); if (f) void act('excel-check', () => sendWorkbook(f, false)); }} accept=".xlsx">{(props) => <Button {...props} size="compact-sm" variant="default" loading={busy === 'excel-check'} disabled={!can}>Check a workbook</Button>}</FileButton>
              <FileButton resetRef={resetImport} onChange={(f) => { resetImport.current?.(); setWorkbook(f); }} accept=".xlsx">{(props) => <Button {...props} size="compact-sm" variant="default" disabled={!can}>Import a workbook</Button>}</FileButton>
            </Group>
            {excelJob && <ExcelRun clientId={clientId} jobId={excelJob} />}
          </Stack>
        )}

        <Stack gap={6}>
          <Text fw={600} fz="sm">History</Text>
          {view.jobs.length === 0 ? <Text c="dimmed" fz="sm">No check or import yet.</Text> : (
            <Table.ScrollContainer minWidth={620}>
              <Table verticalSpacing="xs" fz="sm">
                <Table.Tbody>
                  {view.jobs.map((j) => (
                    <Table.Tr key={j.id}>
                      <Table.Td style={{ whiteSpace: 'nowrap' }}>{shortAt(j.startedAt ?? j.createdAt, tz)}</Table.Td>
                      <Table.Td style={{ whiteSpace: 'nowrap' }}>{kindWord(j)}</Table.Td>
                      <Table.Td>{j.startedBy}</Table.Td>
                      <Table.Td style={{ whiteSpace: 'nowrap' }}>{j.startedAt && j.finishedAt ? duration((Date.parse(j.finishedAt) - Date.parse(j.startedAt)) / 1000) : ''}</Table.Td>
                      <Table.Td>{isOpen(j) ? j.status : jobLine(j, new Date(), tz)}</Table.Td>
                      <Table.Td w={1}>{finished(j) && <Button size="compact-xs" variant="default" onClick={() => setReport(j.id)}>Report</Button>}</Table.Td>
                    </Table.Tr>
                  ))}
                </Table.Tbody>
              </Table>
            </Table.ScrollContainer>
          )}
        </Stack>
      </Stack>

      <ReportModal clientId={clientId} jobId={report} onClose={() => setReport(null)} />
      {owner && (
        <>
          <ConfirmModal opened={stopping != null} onClose={() => setStopping(null)} title={`Stop this ${stopping?.kind === 'Check' ? 'check' : 'import'}`} confirmLabel="Stop"
            onConfirm={async () => { await operatorApi(dataImportPath(clientId, `/jobs/${stopping!.id}/stop`), { method: 'POST', json: {} }); await onChanged(); done('Stopping. Whatever was saved stays.'); }}>
            The {stopping?.kind === 'Check' ? 'check' : 'import'} stops. Whatever an import already saved stays; run the import again to finish it.
          </ConfirmModal>
          <ConfirmModal opened={removing} onClose={() => setRemoving(false)} title="Remove the backup now" confirmLabel="Remove now"
            onConfirm={async () => { await operatorApi(dataImportPath(clientId, '/backup'), { method: 'DELETE' }); await onChanged(); done('The backup was removed.'); }}>
            {view.backup?.fileName} is deleted from storage now. You would need to upload it again to check or import it.
          </ConfirmModal>
          <ConfirmModal opened={goingLive} onClose={() => setGoingLive(false)} title="Go live" confirmLabel="Go live" color="blue"
            onConfirm={async () => { await operatorApi(dataImportPath(clientId, '/go-live'), { method: 'POST', json: {} }); await onChanged(); done(`${clientName} is live.`); }}>
            {GO_LIVE_ASK}
          </ConfirmModal>
          <ConfirmModal opened={workbook != null} onClose={() => setWorkbook(null)} title="Import this workbook" confirmLabel="Import" color="blue"
            onConfirm={async () => { await sendWorkbook(workbook!, true); await onChanged(); }}>
            {workbook?.name} is imported into {clientName} as a whole: if any row has a problem, nothing is saved. Use “Check a workbook” first to see the problems.
          </ConfirmModal>
        </>
      )}
    </Card>
  );
}

/** The Data import section of a client's page (the server's view of it, asked again every 5 seconds while a check or import is waiting or running). */
export function DataImport({ clientId, clientName, owner, onChanged }: { clientId: string; clientName: string; owner: boolean; onChanged: () => Promise<unknown> }) {
  const qc = useQueryClient();
  const q = useQuery({
    queryKey: dataImportKey(clientId), queryFn: () => operatorApi<DataImportView>(dataImportPath(clientId)),
    refetchInterval: (query) => (query.state.data?.jobs.some(isOpen) ? POLL_MS : false),
  });
  if (q.isLoading) return <Card withBorder p="md"><Loader size="sm" /></Card>;
  if (!q.data) return <Alert color="red">{errorText(q.error)}</Alert>;
  const refresh = async () => {
    await Promise.all([qc.invalidateQueries({ queryKey: dataImportKey(clientId) }), qc.invalidateQueries({ queryKey: clientKey(clientId) }), qc.invalidateQueries({ queryKey: CLIENTS_KEY }), qc.invalidateQueries({ queryKey: logKey() }), onChanged()]);
  };
  return <DataImportBody clientId={clientId} clientName={clientName} view={q.data} owner={owner} onChanged={refresh} />;
}
