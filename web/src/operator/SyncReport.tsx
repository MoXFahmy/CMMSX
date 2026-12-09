import { Alert, Button, Group, Loader, Stack, Table, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { errorText, operatorApi } from './api';
import {
  comparisonRows, countRows, dataImportPath, duration, heldLines, jobLine, kindWord, warningsFile, warningsShown,
  type LegacyJob, type LegacyJobDetail, type LegacyReport,
} from './dataImport';

const mbText = (mb: number | null) => (mb == null ? '—' : mb >= 1024 ? `${Math.round((mb / 1024) * 10) / 10} GB` : `${mb} MB`);
const num = (n: number) => n.toLocaleString('en-US');

/** Saves text as a .txt file through the browser (the report's warnings, all of them). */
function downloadText(name: string, text: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
  const a = document.createElement('a');
  a.href = url; a.download = name; document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** The key of one job's detail (`GET /jobs/{id}`): the report window and the sync list share it, so a job is asked for once. */
export const jobDetailKey = (clientId: string, jobId: string | null) => ['operator', 'data-import-job', clientId, jobId];
export const useJobDetail = (clientId: string, jobId: string | null, enabled = true) =>
  useQuery({ enabled: enabled && jobId != null, queryKey: jobDetailKey(clientId, jobId), queryFn: () => operatorApi<LegacyJobDetail>(dataImportPath(clientId, `/jobs/${jobId}`)) });

/** How 4CSQL's counts and CMX's agree, row by row (a run ends with this). */
function Comparison({ report }: { report: LegacyReport }) {
  const rows = comparisonRows(report);
  if (rows.length === 0) return null;
  return (
    <div>
      <Text fw={600} fz="sm" mb={4}>Comparison</Text>
      <Table verticalSpacing={4} fz="sm">
        <Table.Thead><Table.Tr><Table.Th>Kind</Table.Th><Table.Th ta="end">In 4CSQL</Table.Th><Table.Th ta="end">In CMX</Table.Th><Table.Th /></Table.Tr></Table.Thead>
        <Table.Tbody>
          {rows.map((r) => (
            <Table.Tr key={r.key}>
              <Table.Td>{r.label}</Table.Td><Table.Td ta="end">{num(r.source)}</Table.Td><Table.Td ta="end">{num(r.cmx)}</Table.Td>
              <Table.Td c={r.matches ? 'dimmed' : 'orange'} fw={r.matches ? undefined : 600}>{r.matches ? 'Matches' : 'Differs'}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </div>
  );
}

/** The parts whose 4CSQL stored balance and CMX's on-hand quantity differ (a warning only). */
function StockDiffs({ report }: { report: LegacyReport }) {
  const diffs = report.stockDiffs ?? [];
  const count = report.stockDiffCount ?? diffs.length;
  if (count === 0) return null;
  return (
    <div>
      <Text fw={600} fz="sm" mb={4}>Stock differs on {num(count)} {count === 1 ? 'part' : 'parts'} (warning only).</Text>
      <Table verticalSpacing={4} fz="sm">
        <Table.Thead><Table.Tr><Table.Th>Part</Table.Th><Table.Th ta="end">4CSQL balance</Table.Th><Table.Th ta="end">CMX on hand</Table.Th><Table.Th ta="end">CMX ledger</Table.Th></Table.Tr></Table.Thead>
        <Table.Tbody>
          {diffs.map((d, i) => <Table.Tr key={`${d.part}-${i}`}><Table.Td>{d.part}</Table.Td><Table.Td ta="end">{num(d.stored)}</Table.Td><Table.Td ta="end">{num(d.cmx)}</Table.Td><Table.Td ta="end">{num(d.ledger)}</Table.Td></Table.Tr>)}
        </Table.Tbody>
      </Table>
      {count > diffs.length && <Text c="dimmed" fz="xs" mt={4}>The first {diffs.length} are listed.</Text>}
    </div>
  );
}

/**
 * A run's report: the counts (with what a sync removed), what the sync held back and why, the comparison and the stock differences (a sync, 0.45.0),
 * the 4CSQL version, the time it took and the size it measured, and the first 200 warnings (all of them in a .txt).
 */
export function ReportBody({ report, job }: { report: LegacyReport; job: Pick<LegacyJob, 'kind' | 'measuredMb'> }) {
  const counts = countRows(report.counts);
  const removed = counts.some((r) => r.removed != null);
  const held = heldLines(report);
  return (
    <Stack gap="sm">
      <Table verticalSpacing={4} fz="sm">
        <Table.Thead><Table.Tr><Table.Th>Kind</Table.Th><Table.Th ta="end">Created</Table.Th><Table.Th ta="end">Updated</Table.Th>{removed && <Table.Th ta="end">Removed</Table.Th>}</Table.Tr></Table.Thead>
        <Table.Tbody>
          {counts.map((r) => (
            <Table.Tr key={r.kind}><Table.Td>{r.kind}</Table.Td><Table.Td ta="end">{num(r.created)}</Table.Td><Table.Td ta="end">{num(r.updated)}</Table.Td>{removed && <Table.Td ta="end">{num(r.removed ?? 0)}</Table.Td>}</Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
      <Text fz="sm">4CSQL version: {report.legacyVersion ?? 'not stated'} · took {duration(report.seconds)} · measured {mbText(job.measuredMb)}</Text>
      {held.length > 0 && (
        <Alert color="orange" title="Left in CMX">
          <Stack gap={2}>{held.map((l) => <Text key={l} fz="sm">{l}</Text>)}</Stack>
        </Alert>
      )}
      <Comparison report={report} />
      <StockDiffs report={report} />
      <div>
        <Group justify="space-between" mb={4}>
          <Text fw={600} fz="sm">Warnings ({num(report.warnings.length)})</Text>
          {report.warnings.length > 0 && <Button size="compact-xs" variant="default" onClick={() => downloadText(`4csql-${job.kind.toLowerCase()}-warnings.txt`, warningsFile(report.warnings))}>Download all (.txt)</Button>}
        </Group>
        {report.warnings.length === 0 ? <Text c="dimmed" fz="sm">None.</Text> : (
          <Stack gap={2} mah={280} style={{ overflowY: 'auto' }}>
            {warningsShown(report.warnings).map((w, i) => <Text key={i} fz="xs" style={{ overflowWrap: 'anywhere' }}>{w}</Text>)}
            {report.warnings.length > 200 && <Text c="dimmed" fz="xs">The first 200 are shown; “Download all” has every one.</Text>}
          </Stack>
        )}
      </div>
    </Stack>
  );
}

/** One job's report as the window and the sync list show it: its line, its error, and its report (or "No report yet"). */
export function JobReport({ job, tz }: { job: LegacyJobDetail; tz?: string }) {
  return (
    <Stack gap="sm">
      <Text fz="sm">{jobLine(job, new Date(), tz)}</Text>
      {job.error && <Alert color="red" role="alert">{job.error}</Alert>}
      {job.kind === 'TestLink' ? null : job.report ? <ReportBody report={job.report} job={job} /> : !job.error && <Text c="dimmed" fz="sm">No report yet.</Text>}
    </Stack>
  );
}

/** The selected sync's report, read when it is shown. */
export function SyncReport({ clientId, jobId, tz }: { clientId: string; jobId: string; tz?: string }) {
  const q = useJobDetail(clientId, jobId);
  return (
    <Stack gap={4} aria-label="Sync report">
      {q.isLoading ? <Loader size="sm" /> : q.isError ? <Alert color="red" role="alert">{errorText(q.error)}</Alert> : q.data && <><Text fw={600} fz="sm">{kindWord(q.data)} report</Text><JobReport job={q.data} tz={tz} /></>}
    </Stack>
  );
}
