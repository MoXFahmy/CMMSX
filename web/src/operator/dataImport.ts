import { formatBytes } from './clients';

/**
 * The console's Data import section (0.29.7): the shapes of `/api/operator/clients/{id}/data-import` (LegacyImportEndpoints.cs, ConsoleExcelEndpoints.cs)
 * and the words the section shows. Enums are their names; times are ISO.
 */
export type LegacyJobKind = 'Check' | 'Import' | 'TestLink' | 'Sync';
export type LegacyJobStatus = 'Queued' | 'Waiting' | 'Starting' | 'Running' | 'Stopping' | 'Done' | 'Failed' | 'Stopped';

export type LegacyJob = {
  /** A job's source is a backup (`backupId`) or the live link (`linkId`), never both (0.45.0). */
  id: string; kind: LegacyJobKind; status: LegacyJobStatus; backupId: string | null; linkId?: string | null; startedBy: string; createdAt: string; notBefore: string | null;
  startedAt: string | null; heartbeatAt: string | null; finishedAt: string | null; stage: string | null; step: number; steps: number; done: number; total: number;
  measuredMb: number | null; error: string | null; warnings: number | null;
};
export type LegacyBackup = { id: string; fileName: string; bytes: number; status: 'Uploading' | 'Ready' | 'Removed'; uploadedBy: string; startedAt: string; readyAt: string | null };
/** What a test of the live link found out, for an Owner only (LinkFacts.cs). Never the server, login or password. */
export type LinkFacts = { sqlVersion: string; edition: string; database: string; sizeMb: number; legacyVersion: string | null; snapshot: boolean };
export type LegacyLinkTest = { id: string; status: LegacyJobStatus; createdAt: string; finishedAt: string | null; error: string | null; facts?: LinkFacts | null };
/** The client's live 4CSQL link as the section shows it (LegacyLinkEndpoints.cs): whether one is saved, never its details. `sharedFrom` is the client whose link a practice copy uses. */
export type LegacyLinkView = { saved: boolean; savedAt: string | null; savedBy: string | null; sharedFrom: { id: string; name: string } | null; lastTest: LegacyLinkTest | null; lastUsedAt: string | null };
export type ShadowView = { since: string; startedBy: string | null };
export type DataImportView = {
  setupSince: string | null; wentLiveAt: string | null; backup: LegacyBackup | null; lastCheck: LegacyJob | null; jobs: LegacyJob[];
  databaseMb: number; limitMb: number; nightStart: string; nightEnd: string; nightTimeZone: string; largeMb: number; importBlocker: string | null;
  /** 0.45.0. Absent from an older server: read as "no link" and "no shadow sync". */
  link?: LegacyLinkView; linkCheck?: LegacyJob | null; shadow?: ShadowView | null;
  /** The newest 30 syncs, newest first (`jobs` holds no sync). Absent from an older server. */
  syncs?: LegacyJob[];
};
export type LegacyCount = { created: number; updated: number; removed?: number };
/** A kind whose removals a sync held back: how many records, and why (`reason` is "empty", "skipped", "tooMany" or "inUse"). */
export type LegacyHeld = { kind: string; wouldRemove: number; reason: string };
/** One line of a run's comparison: 4CSQL's count next to CMX's. */
export type LegacyComparisonRow = { key: string; source: number; cmx: number; matches: boolean };
export type LegacyStockDiff = { part: string; stored: number; cmx: number; ledger: number };
export type LegacyReport = {
  counts: Record<string, LegacyCount>; warnings: string[]; legacyVersion: string | null; seconds: number;
  snapshot?: boolean; mirror?: boolean; held?: LegacyHeld[]; comparison?: LegacyComparisonRow[]; stockDiffs?: LegacyStockDiff[]; stockDiffCount?: number;
};
/** One job with its report (`GET /jobs/{id}`). A test of the link carries its facts (Owner only) instead. */
export type LegacyJobDetail = LegacyJob & { report?: LegacyReport | null };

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
// The live link and shadow sync (0.45.0), mirrored from LegacyImportTexts.cs and ConsoleClientEndpoints.cs.
export const LinkUnreachable = "The 4CSQL server didn't answer. Check the network path and that SQL Server is running.";
export const LinkLoginFailed = '4CSQL refused the login. Check the login and password saved in the link.';
export const LinkTls = "The 4CSQL server's SQL Server can't make an encrypted connection with TLS 1.2. Update SQL Server on that server first.";
export const LinkCanWrite = 'This login can change the 4CSQL database. Use a login that can only read (db_datareader).';
export const LinkGone = 'The live link was removed.';
export const NeedsPractice = "Only a practice copy can use another client's link.";
export const NoOwnLink = 'That client has no live link of its own.';
export const StopShadowFirst = 'Stop shadow sync first.';
export const UseSyncNow = 'Use Sync now.';
export const NoLink = 'Save the live link first.';
export const NotShadow = 'Shadow sync is off for this client.';
export const PracticeNoShadow = "A practice copy can't run shadow sync.";
export const ShadowAlready = 'Shadow sync is already on for this client.';
export const LinkNotChecked = 'Check the data from the live link first.';
export const LinkFromSelf = "Choose another client's link.";
export const LinkChangedMeanwhile = 'The link was changed at the same moment. Try again.';
export const EnterServer = "Enter the 4CSQL server's address (up to 253 characters).";
export const EnterPort = "Enter the port, from 1 to 65535 (1433 when it isn't changed).";
export const EnterDatabase = "Enter the database's name (up to 128 characters).";
export const EnterLogin = 'Enter the login (up to 128 characters).';
export const EnterPassword = 'Enter the password (up to 128 characters).';
/** The hint under the password field of a saved link: the field itself is always empty, and the console never holds a saved password. */
export const PASSWORD_SAVED = 'Saved. Type it again with any change.';
export const REMOVALS_ASK = 'Records that 4CSQL no longer has will be removed from CMX this time, even past the safety limits.';
export const FINAL_SYNC_ASK = 'Runs now, even at a busy hour. Stop entries in 4CSQL first.';
/** The most syncs the section lists (the server keeps this many, D18). */
export const SYNCS_SHOWN = 30;

/** How often the section asks again while a check or import is waiting or running. */
export const POLL_MS = 5000;
/** The report's warnings the modal lists; the download has them all. */
export const WARNINGS_SHOWN = 200;
/** A ready backup is deleted from the imports bucket this many days after it was uploaded. */
const KEEP_DAYS = 7;

/** What a job is called in the lists and the report's title. */
export function kindWord(j: Pick<LegacyJob, 'kind' | 'linkId' | 'backupId'>): string {
  switch (j.kind) {
    case 'Sync': return '4CSQL sync';
    case 'TestLink': return 'Link test';
    case 'Check': return j.linkId && !j.backupId ? '4CSQL check (live link)' : '4CSQL check';
    default: return j.linkId && !j.backupId ? '4CSQL import (live link)' : '4CSQL import';
  }
}

const OPEN: LegacyJobStatus[] = ['Queued', 'Waiting', 'Starting', 'Running', 'Stopping'];
export const isOpen = (j: Pick<LegacyJob, 'status'>): boolean => OPEN.includes(j.status);
/** The check, import, link test or sync that is waiting or running, if any: one at a time per client. */
export const openJob = (view: Pick<DataImportView, 'jobs' | 'syncs'>): LegacyJob | undefined => view.jobs.find(isOpen) ?? view.syncs?.find(isOpen);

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
/** "1 Dec 2026" in the zone given. */
export const dateOf = (iso: string | null | undefined, timeZone?: string): string => (iso ? parts(iso, timeZone)?.date ?? '—' : '—');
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
      const bits: string[] = [job.stage || (job.kind === 'Check' ? 'Checking' : job.kind === 'Sync' ? 'Syncing' : job.kind === 'TestLink' ? 'Testing the link' : 'Importing')];
      if (job.total > 0) bits.push(`${job.done.toLocaleString('en-US')} of ${job.total.toLocaleString('en-US')}`);
      else if (job.step > 0 && job.steps > 0) bits.push(`step ${job.step} of ${job.steps}`);
      if (started) bits.push(started);
      return bits.join(' · ');
    }
    case 'Done': return `${job.kind === 'Check' ? 'Passed' : job.kind === 'Sync' ? 'Synced' : job.kind === 'TestLink' ? 'The link works' : 'Imported'}${warningsText(job)}`;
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
export function countRows(counts: Record<string, LegacyCount>): { kind: string; created: number; updated: number; removed?: number }[] {
  return Object.keys(counts).sort().map((kind) => ({ kind, created: counts[kind].created, updated: counts[kind].updated, removed: counts[kind].removed }));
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

// ---------------- The live link and shadow sync (0.45.0) ----------------

/** The twelve keys of a run's comparison, in the order the server writes them. */
export const COMPARISON_KEYS = ['sites', 'locations', 'assets', 'people', 'requests', 'workOrders', 'openWorkOrders', 'pmSchedules', 'parts', 'stockOnHand', 'suppliers', 'purchaseOrders'];
/** Their English labels: the same words as the client web's `import.legacy.sync.rows.*`, so the two screens agree. */
const COMPARISON_LABELS: Record<string, string> = {
  sites: 'Sites', locations: 'Locations', assets: 'Assets', people: 'People', requests: 'Work requests', workOrders: 'Work orders', openWorkOrders: 'Open work orders',
  pmSchedules: 'PM schedules', parts: 'Parts', stockOnHand: 'Stock on hand', suppliers: 'Suppliers', purchaseOrders: 'Purchase orders',
};

/** A run's comparison as table rows: the fixed order of the twelve keys, each with its English label; a report from before 0.45.0 has none. */
export function comparisonRows(report: Pick<LegacyReport, 'comparison'>): { key: string; label: string; source: number; cmx: number; matches: boolean }[] {
  const order = (key: string) => { const i = COMPARISON_KEYS.indexOf(key); return i < 0 ? COMPARISON_KEYS.length : i; };
  return [...(report.comparison ?? [])].sort((a, b) => order(a.key) - order(b.key)).map((r) => ({ key: r.key, label: COMPARISON_LABELS[r.key] ?? r.key, source: r.source, cmx: r.cmx, matches: r.matches }));
}

const HELD_WHY: Record<string, string> = {
  empty: '4CSQL returned none', skipped: "4CSQL couldn't be read", tooMany: 'more than 10 % at once', inUse: 'other records still use them',
};
/** What a sync left in CMX and why: "Requests: 15 not removed (4CSQL returned none)". */
export function heldLines(report: Pick<LegacyReport, 'held'>): string[] {
  return (report.held ?? []).map((h) => `${h.kind}: ${h.wouldRemove.toLocaleString('en-US')} not removed (${HELD_WHY[h.reason] ?? 'held back'})`);
}

/** The syncs a section lists, newest first, at most 30. */
export function syncJobs(view: Pick<DataImportView, 'syncs'>): LegacyJob[] {
  return [...(view.syncs ?? [])].filter((j) => j.kind === 'Sync').sort((a, b) => b.createdAt.localeCompare(a.createdAt)).slice(0, SYNCS_SHOWN);
}

/**
 * What Go live warns of: the newest Done sync's comparison, without the stock row (a stock difference is a warning of its own), differs on these rows.
 * Null when it matches, or when there is no finished sync or its report isn't there (the section reads the newest one's report for this).
 */
export function goLiveWarning(view: { syncs?: (LegacyJob & { report?: LegacyReport | null })[] }): string | null {
  const last = (view.syncs ?? []).filter((j) => j.kind === 'Sync' && j.status === 'Done').sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0];
  if (!last?.report) return null;
  const differing = comparisonRows(last.report).filter((r) => r.key !== 'stockOnHand' && !r.matches).map((r) => r.label);
  return differing.length === 0 ? null : `The last sync's comparison differs on: ${differing.join(', ')}.`;
}

/** The newest check of the live link counts only when it passed after the link was last saved (D5): a changed link asks for a new check. */
export function hasLinkCheck(view: Pick<DataImportView, 'link' | 'linkCheck'>): boolean {
  const c = view.linkCheck;
  const saved = view.link?.savedAt;
  return !!c && !!saved && c.status === 'Done' && Date.parse(c.createdAt) >= Date.parse(saved);
}

/** Whether Start shadow sync is open: an own link, checked since it was saved, nothing running, not on yet, not live. The server asks again. */
export function canStartShadow(view: Pick<DataImportView, 'link' | 'linkCheck' | 'shadow' | 'jobs' | 'syncs' | 'wentLiveAt'>): boolean {
  return !!view.link?.saved && !view.link.sharedFrom && !view.shadow && !view.wentLiveAt && !openJob(view) && hasLinkCheck(view);
}

/** Why Start shadow sync can't be pressed, as the line beside it says; null when it can. */
export function startShadowBlocker(view: Pick<DataImportView, 'link' | 'linkCheck' | 'shadow' | 'jobs' | 'syncs' | 'wentLiveAt'>): string | null {
  if (!view.link?.saved) return NoLink;
  if (view.shadow) return ShadowAlready;
  if (openJob(view)) return AlreadyQueued;
  if (view.wentLiveAt) return AlreadyLive;
  if (!hasLinkCheck(view)) return LinkNotChecked;
  return null;
}

/** Why an import from the live link can't start now; null when it can. While shadow sync is on the link is read by Sync now, not by an import. */
export function linkImportBlocker(view: Pick<DataImportView, 'importBlocker' | 'link' | 'linkCheck' | 'shadow'>): string | null {
  if (view.shadow) return UseSyncNow;
  if (!view.link?.saved) return NoLink;
  // The server's blocker is about the backup; its "no backup" and "check the backup" are not the link's.
  if (view.importBlocker && view.importBlocker !== ChooseBackup && view.importBlocker !== CheckFirst) return view.importBlocker;
  return hasLinkCheck(view) ? null : LinkNotChecked;
}

/** The link form as typed; the port is text so an empty one means 1433. */
export type LinkForm = { server: string; port: string; database: string; login: string; password: string };
/**
 * The change handler of one link field. It reads the typed value while the event is still live: React may run the update later, when the
 * browser has already cleared the event's currentTarget, and reading it then threw and blanked the whole console (0.45.0, second key).
 */
export const linkFieldChange = (setForm: (update: (f: LinkForm) => LinkForm) => void, k: keyof LinkForm) =>
  (e: { currentTarget: { value: string } }) => { const value = e.currentTarget.value; setForm((f) => ({ ...f, [k]: value })); };
/** What is wrong with the form, in the server's own words (nothing is sent). The password is asked for with every save: the server keeps no copy to leave unchanged. */
export function linkFormProblem(f: LinkForm): string | null {
  const text = (v: string, max: number) => { const t = v.trim(); return t.length > 0 && t.length <= max; };
  if (!text(f.server, 253)) return EnterServer;
  const port = f.port.trim() === '' ? 1433 : Number(f.port);
  if (!Number.isInteger(port) || port < 1 || port > 65535) return EnterPort;
  if (!text(f.database, 128)) return EnterDatabase;
  if (!text(f.login, 128)) return EnterLogin;
  if (f.password.length === 0 || f.password.length > 128) return EnterPassword;
  return null;
}

/** The latest test of the link in a line: "passed 8 Dec 2026, 12:06 · SQL Server 15.0.2000 Standard · database FourCDB (2 GB) · 4CSQL 9.4", or how it failed or stands. */
export function testLine(t: LegacyLinkTest, timeZone?: string): string {
  if (t.status === 'Done') {
    const f = t.facts;
    const facts = f ? ` · SQL Server ${f.sqlVersion} ${f.edition} · database ${f.database} (${wholeOrOne(f.sizeMb)})${f.legacyVersion ? ` · 4CSQL ${f.legacyVersion}` : ''}${f.snapshot ? ' · snapshot reads on' : ''}` : '';
    return `passed ${atOf(t.finishedAt ?? t.createdAt, timeZone)}${facts}`;
  }
  if (t.status === 'Failed') return `failed ${atOf(t.finishedAt ?? t.createdAt, timeZone)}`;
  if (t.status === 'Stopped') return 'stopped';
  return t.status === 'Running' || t.status === 'Starting' ? 'running…' : 'waiting…';
}

const EMPTY_LINK_FORM: LinkForm = { server: '', port: '1433', database: '', login: '', password: '' };
/**
 * Save the link form: the form is cleared only when the save worked (the server never shows these values again), and kept as typed when a
 * field is missing or the server refuses, so nothing has to be retyped. `save` resolves true on success.
 */
export async function submitLink(form: LinkForm, save: (body: { server: string; port: number; database: string; login: string; password: string }) => Promise<boolean>): Promise<{ problem: string | null; form: LinkForm }> {
  const problem = linkFormProblem(form);
  if (problem) return { problem, form };
  const ok = await save({ server: form.server.trim(), port: form.port.trim() === '' ? 1433 : Number(form.port), database: form.database.trim(), login: form.login.trim(), password: form.password });
  return { problem: null, form: ok ? EMPTY_LINK_FORM : form };
}
