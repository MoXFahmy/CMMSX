import { formatBytes } from './clients';

/**
 * The console's Data import section (0.29.7): the shapes of `/api/operator/clients/{id}/data-import` (LegacyImportEndpoints.cs, ConsoleExcelEndpoints.cs)
 * and the words the section shows. Enums are their names; times are ISO.
 */
export type LegacyJobKind = 'Check' | 'Import';
export type LegacyJobStatus = 'Queued' | 'Waiting' | 'Starting' | 'Running' | 'Stopping' | 'Done' | 'Failed' | 'Stopped';

export type LegacyJob = {
  id: string; kind: LegacyJobKind; status: LegacyJobStatus; backupId: string; startedBy: string; createdAt: string; notBefore: string | null;
  startedAt: string | null; heartbeatAt: string | null; finishedAt: string | null; stage: string | null; step: number; steps: number; done: number; total: number;
  measuredMb: number | null; error: string | null; warnings: number | null;
};
export type LegacyBackup = { id: string; fileName: string; bytes: number; status: 'Uploading' | 'Ready' | 'Removed'; uploadedBy: string; startedAt: string; readyAt: string | null };
export type DataImportView = {
  setupSince: string | null; wentLiveAt: string | null; backup: LegacyBackup | null; lastCheck: LegacyJob | null; jobs: LegacyJob[];
  databaseMb: number; limitMb: number; nightStart: string; nightEnd: string; nightTimeZone: string; largeMb: number; importBlocker: string | null;
};
export type LegacyCount = { created: number; updated: number };
/** One job with its report (`GET /jobs/{id}`). */
export type LegacyJobDetail = LegacyJob & { report?: { counts: Record<string, LegacyCount>; warnings: string[]; legacyVersion: string | null; seconds: number } | null };

export const dataImportKey = (clientId: string) => ['operator', 'data-import', clientId];
export const dataImportPath = (clientId: string, rest = '') => `/clients/${clientId}/data-import${rest}`;

/** The server's own refusals (LegacyImportTexts.cs), so the console can say them before asking. Keep them in step. */
export const ChooseBackup = 'Choose a SQL Server backup (.bak) of up to 15 GB.';
export const CheckFirst = 'Check this backup first.';
export const NotWritable = 'This client is read-only or suspended, so nothing can be imported.';
export const AlreadyLive = 'This client is live, so 4CSQL imports are closed.';
export const HasWorkData = "This client already holds work data, so a 4CSQL import can't start here. Use a new organization.";
export const AlreadyQueued = 'A check or import is already waiting or running for this client.';
export const GO_LIVE_ASK = "4CSQL imports end for this client and PM work orders start from 4CSQL's next due dates. Go live?";

/** How often the section asks again while a check or import is waiting or running. */
export const POLL_MS = 5000;
/** The report's warnings the modal lists; the download has them all. */
export const WARNINGS_SHOWN = 200;
/** A ready backup is deleted from the imports bucket this many days after it was uploaded. */
const KEEP_DAYS = 7;

const OPEN: LegacyJobStatus[] = ['Queued', 'Waiting', 'Starting', 'Running', 'Stopping'];
export const isOpen = (j: Pick<LegacyJob, 'status'>): boolean => OPEN.includes(j.status);

const pad = (n: number) => String(n).padStart(2, '0');
function parts(iso: string, timeZone?: string) {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return null;
  const date = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone }).format(d);
  const time = new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone }).format(d);
  return { date, time, day: date.replace(/ \d{4}$/, '') };
}
/** "22:00" in the zone given (the browser's own when none). */
export const timeOf = (iso: string | null | undefined, timeZone?: string): string => (iso ? parts(iso, timeZone)?.time ?? '' : '');
/** "1 Dec 2026, 09:12" in the zone given. */
export const atOf = (iso: string | null | undefined, timeZone?: string): string => { const p = iso ? parts(iso, timeZone) : null; return p ? `${p.date}, ${p.time}` : '—'; };
/** "1 Dec 09:12" (no year), for the history. */
export const shortAt = (iso: string | null | undefined, timeZone?: string): string => { const p = iso ? parts(iso, timeZone) : null; return p ? `${p.day} ${p.time}` : '—'; };

/** Megabytes as gigabytes to one decimal, a whole number without ".0" (9216 MB is "9 GB", 1229 MB is "1.2 GB"). */
const wholeOrOne = (mb: number) => `${Math.round((mb / 1024) * 10) / 10} GB`;

/** "Large import: waits for the night window, starts at 22:00": the time in the night window's own zone. */
export const nightNote = (notBefore: string, timeZone: string): string => `Large import: waits for the night window, starts at ${timeOf(notBefore, timeZone)}`;

const plural = (n: number, one: string, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;
const warningsText = (j: Pick<LegacyJob, 'warnings'>) => (j.warnings == null ? '' : j.warnings === 0 ? '' : ` · ${plural(j.warnings, 'warning')}`);

/**
 * What a job's line says: its progress while it waits or runs, how it ended after. A machine stage (download, restore, cleanup) is reported with
 * step 0, so it shows by name only; a counted stage shows "done of total"; one with neither shows "step n of m".
 */
export function jobLine(job: LegacyJob, _now: Date, timeZone?: string): string {
  const started = job.startedAt ? `started ${timeOf(job.startedAt, timeZone)}` : '';
  switch (job.status) {
    case 'Queued': return 'Waiting for another import to finish';
    case 'Waiting': return job.notBefore ? nightNote(job.notBefore, timeZone ?? 'UTC') : 'Large import: waits for the night window';
    case 'Starting': return 'Starting the import machine…';
    case 'Stopping': return 'Stopping… whatever was saved stays.';
    case 'Running': {
      const bits: string[] = [job.stage || (job.kind === 'Check' ? 'Checking' : 'Importing')];
      if (job.total > 0) bits.push(`${job.done.toLocaleString('en-US')} of ${job.total.toLocaleString('en-US')}`);
      else if (job.step > 0 && job.steps > 0) bits.push(`step ${job.step} of ${job.steps}`);
      if (started) bits.push(started);
      return bits.join(' · ');
    }
    case 'Done': return `${job.kind === 'Check' ? 'Passed' : 'Imported'}${warningsText(job)}`;
    case 'Failed': return job.error ? `Failed: ${job.error}` : 'Failed';
    case 'Stopped': return 'Stopped';
  }
}

/** Why an import can't start now, as the Import button says it; null when it can. The server decides (`importBlocker`); a missing ready backup or passed check is told here too. */
export function importBlocker(view: Pick<DataImportView, 'importBlocker' | 'backup' | 'lastCheck'>): string | null {
  if (view.importBlocker) return view.importBlocker;
  if (view.backup?.status !== 'Ready') return ChooseBackup;
  if (view.lastCheck?.status !== 'Done') return CheckFirst;
  return null;
}

/** "MEG.bak · 2.6 GB · uploaded 1 Dec 2026, 09:12 by Mohamed · removed on 8 Dec 2026". */
export function backupLine(b: LegacyBackup, timeZone?: string): string {
  const size = formatBytes(b.bytes);
  if (b.status !== 'Ready' || !b.readyAt) return `${b.fileName} · ${size} · upload started ${atOf(b.startedAt, timeZone)} by ${b.uploadedBy}`;
  const gone = new Date(Date.parse(b.readyAt) + KEEP_DAYS * 86_400_000).toISOString();
  return `${b.fileName} · ${size} · uploaded ${atOf(b.readyAt, timeZone)} by ${b.uploadedBy} · removed on ${parts(gone, timeZone)?.date ?? ''}`;
}

/** "Passed 1 Dec 2026, 09:40 · 41 warnings · adds about 0.5 GB (database: 1.2 of 9 GB)", or how the check ended or stands. */
export function checkLine(view: DataImportView): string {
  const c = view.lastCheck;
  if (!c) return 'Not checked yet';
  const tz = view.nightTimeZone;
  if (c.status === 'Done') {
    const adds = c.measuredMb != null ? ` · adds about ${wholeOrOne(c.measuredMb)} (database: ${wholeOrOne(view.databaseMb).replace(' GB', '')} of ${wholeOrOne(view.limitMb)})` : '';
    return `Passed ${atOf(c.finishedAt, tz)}${warningsText(c)}${adds}`;
  }
  return jobLine(c, new Date(), tz);
}

/** The report's counts, in name order. */
export function countRows(counts: Record<string, LegacyCount>): { kind: string; created: number; updated: number }[] {
  return Object.keys(counts).sort().map((kind) => ({ kind, created: counts[kind].created, updated: counts[kind].updated }));
}
export const warningsShown = (warnings: string[]): string[] => warnings.slice(0, WARNINGS_SHOWN);
/** Every warning on its own line, for the .txt download. */
export const warningsFile = (warnings: string[]): string => warnings.join('\n');

/** "52 min", "1 h 5 min", "40 s" from the seconds a run took. */
export function duration(seconds: number): string {
  if (!(seconds > 0)) return '—';
  if (seconds < 90) return `${Math.round(seconds)} s`;
  const m = Math.round(seconds / 60);
  return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${pad(m % 60)} min`;
}
