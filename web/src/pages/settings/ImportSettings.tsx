import { useEffect, useRef, useState } from 'react';
import { Accordion, Alert, Badge, Button, Card, FileInput, Group, List, Modal, Progress, ScrollArea, Select, Stack, Table, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { DataTable } from 'mantine-datatable';
import { IconAlertTriangle, IconCheck, IconDownload, IconFileSpreadsheet, IconUpload } from '@tabler/icons-react';
import { api, apiBlob, get, getBackground } from '@/api/client';
import type { Category, ImportJob, ImportResult, LegacyImport, LegacyImportsAnswer, RowResult, SheetResult } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { bannerDateTime } from '@/subscription';
import { pick } from '@/components/bilingual';
import { fmtDateTime, fromNow, notifyError } from '@/components/utils';
import { anyActive, canImport, fileKey, jobLabel, refreshesAll, totals, type Checked } from './importView';

/** At most this many rows of a sheet are listed in the preview; the rest are counted. */
const SHOWN = 200;

const OUTCOME_COLOR: Record<RowResult['outcome'], string> = { New: 'teal', Changed: 'blue', Unchanged: 'gray', Problem: 'red' };
const JOB_COLOR: Record<ImportJob['status'], string> = { Queued: 'gray', Running: 'blue', Done: 'teal', Failed: 'red' };

export function saveBlob(blob: Blob, name: string) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob); a.download = name; a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}

/** At most this many of a 4CSQL import's warnings are listed; the rest are counted. */
const WARNINGS_SHOWN = 200;
const LEGACY_COLOR: Record<LegacyImport['status'], string> = { Done: 'teal', Failed: 'red', Stopped: 'gray' };
/** The twelve keys of a sync's comparison, in the server's order (LegacyComparison, 0.45.0); each has a label under import.legacy.sync.rows. */
const COMPARISON_KEYS = ['sites', 'locations', 'assets', 'people', 'requests', 'workOrders', 'openWorkOrders', 'pmSchedules', 'parts', 'stockOnHand', 'suppliers', 'purchaseOrders'];

/** The warnings of a 4CSQL import to list (the first 200) and how many more there were. */
export function legacyWarnings(job: Pick<LegacyImport, 'warnings' | 'warningCount'>): { shown: string[]; more: number } {
  const shown = job.warnings.slice(0, WARNINGS_SHOWN);
  return { shown, more: Math.max(0, Math.max(job.warningCount, job.warnings.length) - shown.length) };
}

/** What one 4CSQL import moved, and what it warned about. */
export function LegacyReportView({ job }: { job: LegacyImport }) {
  const { t } = useTranslation();
  const kinds = Object.entries(job.counts);
  const removedShown = kinds.some(([, c]) => (c.removed ?? 0) > 0); // a sync's removals (0.45.0)
  const { shown, more } = legacyWarnings(job);
  return (
    <Stack gap="md">
      <div>
        <Text fw={600} mb={4}>{t('import.legacy.counts')}</Text>
        {kinds.length === 0 ? <Text fz="sm" c="dimmed">{t('import.legacy.noCounts')}</Text> : (
          <Table striped withTableBorder>
            <Table.Thead><Table.Tr><Table.Th>{t('import.legacy.kind')}</Table.Th><Table.Th ta="end">{t('import.legacy.created')}</Table.Th><Table.Th ta="end">{t('import.legacy.updated')}</Table.Th>{removedShown && <Table.Th ta="end">{t('import.legacy.removed')}</Table.Th>}</Table.Tr></Table.Thead>
            <Table.Tbody>
              {kinds.map(([kind, c]) => (
                <Table.Tr key={kind}><Table.Td>{kind}</Table.Td><Table.Td ta="end">{c.created.toLocaleString('en-US')}</Table.Td><Table.Td ta="end">{c.updated.toLocaleString('en-US')}</Table.Td>{removedShown && <Table.Td ta="end">{(c.removed ?? 0).toLocaleString('en-US')}</Table.Td>}</Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        )}
      </div>
      <div>
        <Text fw={600} mb={4}>{t('import.legacy.warnings')}</Text>
        {shown.length === 0 ? <Text fz="sm" c="dimmed">{t('import.legacy.noWarnings')}</Text> : (
          <ScrollArea.Autosize mah={280}>
            <List size="sm" spacing={2}>{shown.map((w, i) => <List.Item key={i}>{w}</List.Item>)}</List>
          </ScrollArea.Autosize>
        )}
        {more > 0 && <Text fz="sm" c="dimmed" mt="xs">{t('import.legacy.moreWarnings', { count: more.toLocaleString('en-US') })}</Text>}
      </div>
    </Stack>
  );
}

/** "Moved from 4CSQL" (0.29.7): the imports CWorks ran into this organization, each with its report. Nothing is shown when there were none. */
export function LegacyImportsList({ items: all }: { items: LegacyImport[] | undefined }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState<LegacyImport | null>(null);
  const items = all?.filter((j) => j.kind !== 'Sync'); // the nightly syncs have their own card
  if (!items || items.length === 0) return null;
  return (
    <Card withBorder p={0}>
      <Title order={5} p="md">{t('import.legacy.title')}</Title>
      <Table>
        <Table.Thead><Table.Tr><Table.Th>{t('import.legacy.when')}</Table.Th><Table.Th>{t('import.legacy.by')}</Table.Th><Table.Th>{t('import.legacy.status')}</Table.Th><Table.Th /></Table.Tr></Table.Thead>
        <Table.Tbody>
          {items.map((j) => (
            <Table.Tr key={j.id}>
              <Table.Td><Text fz="sm" title={fmtDateTime(j.startedAt)}>{fmtDateTime(j.startedAt)}</Text></Table.Td>
              <Table.Td><Text fz="sm">{j.startedBy}</Text></Table.Td>
              <Table.Td><Badge variant="light" color={LEGACY_COLOR[j.status]}>{t(`import.legacy.statuses.${j.status}`)}</Badge></Table.Td>
              <Table.Td ta="end"><Button size="xs" variant="default" onClick={() => setOpen(j)}>{t('import.legacy.report')}</Button></Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
      <Modal opened={open !== null} onClose={() => setOpen(null)} size="lg" title={open ? `${t('import.legacy.title')} · ${fmtDateTime(open.startedAt)}` : ''}>
        {open && <LegacyReportView job={open} />}
      </Modal>
    </Card>
  );
}

/** One sync's comparison (0.45.0): what 4CSQL has next to what CMX has for each of the twelve keys, with Matches or Differs. */
export function LegacyComparisonTable({ rows }: { rows: LegacyImport['comparison'] }) {
  const { t } = useTranslation();
  const byKey = new Map(rows.map((r) => [r.key, r]));
  const shown = [...COMPARISON_KEYS.filter((k) => byKey.has(k)), ...rows.map((r) => r.key).filter((k) => !COMPARISON_KEYS.includes(k))];
  if (shown.length === 0) return null;
  return (
    <Table striped withTableBorder>
      <Table.Thead><Table.Tr><Table.Th /><Table.Th ta="end">{t('import.legacy.sync.inSource')}</Table.Th><Table.Th ta="end">{t('import.legacy.sync.inCmx')}</Table.Th><Table.Th /></Table.Tr></Table.Thead>
      <Table.Tbody>
        {shown.map((k) => {
          const r = byKey.get(k)!;
          return (
            <Table.Tr key={k}>
              <Table.Td>{COMPARISON_KEYS.includes(k) ? t(`import.legacy.sync.rows.${k}`) : k}</Table.Td>
              <Table.Td ta="end">{r.source.toLocaleString('en-US')}</Table.Td><Table.Td ta="end">{r.cmx.toLocaleString('en-US')}</Table.Td>
              <Table.Td><Badge variant="light" color={r.matches ? 'teal' : 'orange'}>{r.matches ? t('import.legacy.sync.matches') : t('import.legacy.sync.differs')}</Badge></Table.Td>
            </Table.Tr>
          );
        })}
      </Table.Tbody>
    </Table>
  );
}

/** What one nightly sync did: the comparison, the stock line (a warning only), and what it removed or held back. */
function LegacySyncDetail({ job }: { job: LegacyImport }) {
  const { t } = useTranslation();
  return (
    <Stack gap="md">
      <LegacyComparisonTable rows={job.comparison} />
      {job.stockDiffCount > 0 && <Alert color="orange" icon={<IconAlertTriangle size={18} />}>{t('import.legacy.sync.stockDiffers', { count: job.stockDiffCount })}</Alert>}
      {job.removed > 0 && <Text fz="sm">{t('import.legacy.sync.removedCount', { count: job.removed })}</Text>}
      {job.held.length > 0 && (
        <div>
          <Text fw={600} mb={4}>{t('import.legacy.sync.heldTitle')}</Text>
          <List size="sm" spacing={2}>{job.held.map((h, i) => <List.Item key={i}>{h.kind} ({h.wouldRemove.toLocaleString('en-US')}): {t(`import.legacy.sync.held.${h.reason}`)}</List.Item>)}</List>
        </div>
      )}
      <LegacyReportView job={job} />
    </Stack>
  );
}

/**
 * "4CSQL sync" (0.45.0): while the organization is in shadow sync, when the last nightly copy ended and each sync with its result and
 * its morning comparison. Nothing is shown outside shadow sync. <c>startedBy</c> is shown as the server gives it.
 */
export function ShadowSyncCard({ shadow, jobs, timeZone }: { shadow: LegacyImportsAnswer['shadow'] | undefined; jobs: LegacyImport[] | undefined; timeZone?: string }) {
  const { t } = useTranslation();
  const syncs = (jobs ?? []).filter((j) => j.kind === 'Sync');
  if (!shadow) return null;
  return (
    <Card withBorder>
      <Group justify="space-between" mb="sm">
        <Title order={5}>{t('import.legacy.sync.title')}</Title>
        <Text fz="sm" c="dimmed">{t('import.legacy.sync.lastCopy')}: {shadow.lastCopyAt ? bannerDateTime(shadow.lastCopyAt, timeZone) : t('import.legacy.sync.noCopy')}</Text>
      </Group>
      {syncs.length === 0 ? <Text fz="sm" c="dimmed">{t('import.legacy.sync.empty')}</Text> : (
        <Accordion variant="separated" defaultValue={syncs[0].id}>
          {syncs.map((j) => (
            <Accordion.Item key={j.id} value={j.id}>
              <Accordion.Control>
                <Group gap="sm">
                  <Text fz="sm" fw={500}>{bannerDateTime(j.startedAt, timeZone)}</Text>
                  <Text fz="sm" c="dimmed">{j.startedBy}</Text>
                  <Badge variant="light" color={LEGACY_COLOR[j.status]}>{t(`import.legacy.statuses.${j.status}`)}</Badge>
                </Group>
              </Accordion.Control>
              <Accordion.Panel><LegacySyncDetail job={j} /></Accordion.Panel>
            </Accordion.Item>
          ))}
        </Accordion>
      )}
    </Card>
  );
}

/** "2 min" — how long a finished job took. */
const took = (j: ImportJob) => (j.startedAt && j.finishedAt ? `${Math.max(1, Math.round((Date.parse(j.finishedAt) - Date.parse(j.startedAt)) / 1000))} s` : '—');

/**
 * Settings › Import: download the template or the current data, choose a filled workbook, check it (nothing is saved),
 * then import it. Checks and imports run in the background (0.26.0): the page follows the job, which goes on if the page is
 * left, and lists past ones. Rows with problems can be downloaded with the reason beside each.
 */
export function ImportSettings() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const [params, setParams] = useSearchParams();
  const [file, setFile] = useState<File | null>(null);
  const [checked, setChecked] = useState<Checked | null>(null);
  const [jobId, setJobId] = useState<string | null>(params.get('job'));
  const [busy, setBusy] = useState<'check' | 'run' | 'problems' | 'specs' | null>(null);
  const [sheetCategory, setSheetCategory] = useState<string | null>(null);
  const { data: categories } = useQuery({ queryKey: ['categories'], queryFn: () => get<Category[]>('/asset-categories') });

  const { data: job } = useQuery({
    queryKey: ['import-job', jobId],
    queryFn: () => getBackground<ImportJob>(`/import/jobs/${jobId}`),
    enabled: !!jobId,
    refetchInterval: (q) => (q.state.data && (q.state.data.status === 'Queued' || q.state.data.status === 'Running') ? 1500 : false),
  });
  const { data: history, isFetching: historyLoading } = useQuery({
    queryKey: ['import-jobs'], queryFn: () => getBackground<ImportJob[]>('/import/jobs'), refetchInterval: (q) => (anyActive(q.state.data) ? 3000 : false),
  });
  const { me } = useAuth();
  // 0.45.0: { shadow, jobs }; shadow is null unless the organization is in shadow sync.
  const { data: legacy } = useQuery({ queryKey: ['import-legacy'], queryFn: () => get<LegacyImportsAnswer>('/import/legacy') });
  // The job this page saw waiting or running: only its finish refreshes every screen.
  const watched = useRef<string | null>(null);
  useEffect(() => { if (job && (job.status === 'Queued' || job.status === 'Running')) watched.current = job.id; }, [job?.id, job?.status]); // eslint-disable-line react-hooks/exhaustive-deps
  const finished = job?.status === 'Done' || job?.status === 'Failed';
  const result: ImportResult | null = job?.status === 'Done' ? job.result ?? null : null;
  // When a job finishes: the history shows it, and a saved import refreshes every screen.
  useEffect(() => {
    if (!finished) return;
    void qc.invalidateQueries({ queryKey: ['import-jobs'] });
    if (refreshesAll(job, watched.current)) void qc.invalidateQueries({ predicate: (q) => q.queryKey[0] !== 'import-job' });
  }, [finished, job?.id]); // eslint-disable-line react-hooks/exhaustive-deps

  const form = () => { const fd = new FormData(); fd.append('file', file!); return fd; };
  const send = async (step: 'check' | 'run') => {
    if (!file) return;
    setBusy(step);
    try {
      const r = await api<{ id: string }>(`/import/${step}`, { method: 'POST', body: form() });
      setJobId(r.id);
      watched.current = r.id; // sent from here: its finish counts even if it ends before the page first sees it running
      if (step === 'check') setChecked({ jobId: r.id, key: fileKey(file) });
      if (params.has('job')) { params.delete('job'); setParams(params, { replace: true }); }
      await qc.invalidateQueries({ queryKey: ['import-jobs'] });
    } catch (e) { notifyError(e); } finally { setBusy(null); }
  };
  const problems = async () => {
    if (!jobId) return;
    setBusy('problems');
    try { saveBlob(await apiBlob(`/import/jobs/${jobId}/problems`), 'CMX-import-problems.xlsx'); }
    catch (e) { notifyError(e); } finally { setBusy(null); }
  };
  // 0.32.0: the specification sheet of one category, fetched with the sign-in like the problem rows (same permission as the data download).
  const specSheet = async () => {
    if (!sheetCategory) return;
    setBusy('specs');
    try { saveBlob(await apiBlob(`/import/specifications?categoryId=${encodeURIComponent(sheetCategory)}&ui-culture=${encodeURIComponent(i18n.language || 'en')}`), 'CMX-specification-sheet.xlsx'); }
    catch (e) { notifyError(e); } finally { setBusy(null); }
  };
  const running = job && !finished;
  const waiting = running ? jobLabel(job, t) : '';

  const sum = result ? totals(result) : null;
  const lang = `?ui-culture=${encodeURIComponent(i18n.language || 'en')}`;

  return (
    <Stack>
      <Card withBorder>
        <Title data-help="settings.import.kind" order={4} mb={4}>{t('import.title')}</Title>
        <Text c="dimmed" fz="sm" mb="md">{t('import.intro')}</Text>
        <Text fw={600} mb="xs">{t('import.step1')}</Text>
        <Group>
          <Button data-help="settings.import.template" component="a" href={`/api/import/template${lang}`} variant="default" leftSection={<IconFileSpreadsheet size={16} />}>{t('import.template')}</Button>
          <Button component="a" href={`/api/import/current${lang}`} variant="default" leftSection={<IconDownload size={16} />}>{t('import.current')}</Button>
        </Group>
        <Text fw={600} mt="lg">{t('import.specSheet')}</Text>
        <Text c="dimmed" fz="sm" mb="xs">{t('import.specSheetHint')}</Text>
        <Group align="end">
          <Select w={260} aria-label={t('import.specSheetCategory')} placeholder={t('import.specSheetCategory')} searchable clearable value={sheetCategory} onChange={setSheetCategory}
            data={(categories ?? []).map((c) => ({ value: c.id, label: pick(c.name, c.nameAr) }))} />
          <Button variant="default" leftSection={<IconDownload size={16} />} onClick={specSheet} loading={busy === 'specs'} disabled={!sheetCategory || busy !== null}>{t('import.specSheetDownload')}</Button>
        </Group>
        <Text fw={600} mt="lg" mb="xs">{t('import.step2')}</Text>
        <Group align="end">
          <FileInput data-help="settings.import.file" w={320} accept=".xlsx,.csv" placeholder={t('import.choose')} value={file} onChange={setFile} clearable leftSection={<IconUpload size={16} />} />
          <Button onClick={() => send('check')} loading={busy === 'check'} disabled={!file || busy !== null || !!running}>{t('import.check')}</Button>
        </Group>
      </Card>

      {running && (
        <Card withBorder>
          <Stack gap="xs">
            <Group justify="space-between"><Text fw={600}>{job.fileName}</Text><Text fz="sm" c="dimmed">{waiting}</Text></Group>
            <Progress value={job.status === 'Running' && job.rowsTotal > 0 ? Math.min(100, (job.rowsDone / job.rowsTotal) * 100) : 0}
              animated striped={job.status === 'Queued'} />
            <Text fz="xs" c="dimmed">{t('import.goesOn')}</Text>
          </Stack>
        </Card>
      )}

      {job?.status === 'Failed' && <Alert color="orange" icon={<IconAlertTriangle size={18} />}>{job.error}</Alert>}
      {result?.stopped && <Alert color="orange" icon={<IconAlertTriangle size={18} />}>{result.stopped}</Alert>}

      {result && !result.stopped && sum && (
        <Card data-help="settings.import.check" withBorder>
          {result.saved
            ? <Alert color="teal" icon={<IconCheck size={18} />} mb="md">{t('import.done', { saved: sum.new + sum.changed, skipped: sum.problems })}</Alert>
            : <Title order={5} mb="sm">{t('import.step3')}</Title>}
          <Table striped withTableBorder mb="md">
            <Table.Thead>
              <Table.Tr>
                <Table.Th>{t('import.sheet')}</Table.Th><Table.Th ta="end">{t('import.new')}</Table.Th><Table.Th ta="end">{t('import.changed')}</Table.Th>
                <Table.Th ta="end">{t('import.unchanged')}</Table.Th><Table.Th ta="end">{t('import.problems')}</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {result.sheets.map((s) => (
                <Table.Tr key={s.sheet}>
                  <Table.Td>{t(`import.sheets.${s.sheet}`)}</Table.Td><Table.Td ta="end">{s.new}</Table.Td><Table.Td ta="end">{s.changed}</Table.Td>
                  <Table.Td ta="end">{s.unchanged}</Table.Td><Table.Td ta="end" c={s.problems ? 'red' : undefined}>{s.problems}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
          {result.sheets.length === 0 && <Text c="dimmed" mb="md">{t('import.nothing')}</Text>}

          <Accordion variant="separated" multiple mb="md">
            {result.sheets.filter((s) => s.rows.length > 0 || s.ignoredColumns.length > 0).map((s) => <SheetRows key={s.sheet} sheet={s} />)}
          </Accordion>

          {result.newLookups.length > 0 && (
            <Alert color="gray" mb="sm" title={t('import.newLookups')}><Text fz="sm">{result.newLookups.join(', ')}</Text></Alert>
          )}
          {result.notes.map((n) => <Alert key={n} color="gray" mb="sm">{n}</Alert>)}

          <Group>
            {!result.saved && (
              <Button data-help="settings.import.run" onClick={() => send('run')} loading={busy === 'run'} disabled={!canImport(job, checked, file) || busy !== null || !!running}>
                {t('import.run')}
              </Button>
            )}
            {!result.saved && <Text fz="sm" c="dimmed">{t('import.willSave', { count: sum.new + sum.changed })}</Text>}
            {sum.problems > 0 && (
              <Button variant="default" onClick={problems} loading={busy === 'problems'} disabled={busy !== null} leftSection={<IconDownload size={16} />}>
                {t('import.problemRows')}
              </Button>
            )}
          </Group>
        </Card>
      )}
      <ShadowSyncCard shadow={legacy?.shadow} jobs={legacy?.jobs} timeZone={me?.tenant.settings.timeZone} />
      <LegacyImportsList items={legacy?.jobs} />
      <Card withBorder p={0}>
        <Title order={5} p="md">{t('import.history')}</Title>
        <DataTable minHeight={120} fetching={historyLoading} records={history ?? []} noRecordsText={t('import.noHistory')}
          onRowClick={({ record }) => setJobId(record.id)} rowStyle={() => ({ cursor: 'pointer' })}
          columns={[
            { accessor: 'fileName', title: t('import.file'), render: (j) => <Stack gap={0}><Text fz="sm">{j.fileName}</Text><Text fz="xs" c="dimmed">{j.save ? t('import.anImport') : t('import.aCheck')}</Text></Stack> },
            { accessor: 'userName', title: t('import.by'), render: (j) => <Stack gap={0}><Text fz="sm">{j.userName ?? '—'}</Text><Text fz="xs" c="dimmed" title={fmtDateTime(j.createdAt)}>{fromNow(j.createdAt)}</Text></Stack> },
            { accessor: 'finishedAt', title: t('import.took'), render: (j) => took(j) },
            { accessor: 'status', title: t('common.status'), render: (j) => <Badge variant="light" color={JOB_COLOR[j.status]}>{t(`import.jobStatus.${j.status}`)}</Badge> },
          ]} />
      </Card>
    </Stack>
  );
}

function SheetRows({ sheet }: { sheet: SheetResult }) {
  const { t, i18n } = useTranslation();
  const arrow = i18n.dir() === 'rtl' ? '←' : '→';
  const shown = sheet.rows.slice(0, SHOWN);
  return (
    <Accordion.Item value={sheet.sheet}>
      <Accordion.Control>{t(`import.sheets.${sheet.sheet}`)}</Accordion.Control>
      <Accordion.Panel>
        {sheet.ignoredColumns.length > 0 && <Text fz="sm" c="dimmed" mb="xs">{t('import.ignored', { list: sheet.ignoredColumns.join(', ') })}</Text>}
        <Stack gap={6}>
          {shown.map((r) => (
            <div key={r.row}>
              <Group gap="xs">
                <Badge size="sm" variant="light" color={OUTCOME_COLOR[r.outcome]}>{t(`import.outcome.${r.outcome}`)}</Badge>
                <Text fz="sm" fw={500}>{t('import.row', { row: r.row })}{r.key ? ` · ${r.key}` : ''}</Text>
              </Group>
              {r.problems.length > 0 && <List size="sm" c="red" ms="md">{r.problems.map((p) => <List.Item key={p}>{p}</List.Item>)}</List>}
              {r.changes.length > 0 && (
                <List size="sm" ms="md">
                  {r.changes.map((ch) => <List.Item key={ch.column}>{ch.column}: {ch.old ?? '—'} {arrow} {ch.new ?? '—'}</List.Item>)}
                </List>
              )}
            </div>
          ))}
          {sheet.rows.length > SHOWN && <Text fz="sm" c="dimmed">{t('import.more', { count: sheet.rows.length - SHOWN })}</Text>}
        </Stack>
      </Accordion.Panel>
    </Accordion.Item>
  );
}
