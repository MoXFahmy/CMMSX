import { describe, expect, it } from 'vitest';
import {
  AlreadyLive, AlreadyQueued, CheckFirst, ChooseBackup, HasWorkData, NotWritable, backupLine, checkLine, countRows, importBlocker, isOpen, jobLine, nightNote, warningsFile, warningsShown,
  COMPARISON_KEYS, LinkNotChecked, UseSyncNow, canStartShadow, comparisonRows, goLiveWarning, heldLines, kindWord, linkFieldChange, linkFormProblem, linkImportBlocker, syncJobs, submitLink,
  type DataImportView, type LegacyJob, type LegacyJobDetail, type LegacyLinkView,
} from './dataImport';

const TZ = 'Africa/Cairo';
const job = (over: Partial<LegacyJob> = {}): LegacyJob => ({
  id: 'j1', kind: 'Import', status: 'Running', backupId: 'b1', startedBy: 'Mohamed', createdAt: '2026-12-01T19:55:00Z', notBefore: null, startedAt: '2026-12-01T20:00:00Z',
  heartbeatAt: null, finishedAt: null, stage: 'Importing work orders', step: 5, steps: 9, done: 120000, total: 290225, measuredMb: null, error: null, warnings: null, ...over,
});
const view = (over: Partial<DataImportView> = {}): DataImportView => ({
  setupSince: '2026-12-01T07:00:00Z', wentLiveAt: null,
  backup: { id: 'b1', fileName: 'MEG.bak', bytes: 2.6 * 1024 ** 3, status: 'Ready', uploadedBy: 'Mohamed', startedAt: '2026-12-01T07:00:00Z', readyAt: '2026-12-01T07:12:00Z' },
  lastCheck: job({ kind: 'Check', status: 'Done', warnings: 41, measuredMb: 512, finishedAt: '2026-12-01T07:40:00Z' }), jobs: [],
  databaseMb: 1229, limitMb: 9216, nightStart: '22:00', nightEnd: '06:00', nightTimeZone: TZ, largeMb: 200, importBlocker: null, ...over,
});

describe('jobLine', () => {
  it('shows a running import with its stage, progress and start time', () => {
    expect(jobLine(job(), new Date(), TZ)).toBe('Importing work orders · 120,000 of 290,225 · started 22:00');
  });
  it('says a large import waits for the night window and when it starts', () => {
    expect(jobLine(job({ status: 'Waiting', notBefore: '2026-12-01T20:00:00Z', startedAt: null, stage: null }), new Date(), TZ)).toBe('Large import: waits for the night window, starts at 22:00');
  });
  it('says a queued job waits for another to finish', () => {
    expect(jobLine(job({ status: 'Queued', startedAt: null, stage: null }), new Date(), TZ)).toBe('Waiting for another import to finish');
  });
  it('shows a machine stage (step 0) by its name, without "step n of m"', () => {
    expect(jobLine(job({ stage: 'Restoring the backup', step: 0, steps: 9, done: 0, total: 0 }), new Date(), TZ)).toBe('Restoring the backup · started 22:00');
  });
  it('shows the step when there is no count yet', () => {
    expect(jobLine(job({ stage: 'Reading assets', step: 2, steps: 9, done: 0, total: 0 }), new Date(), TZ)).toBe('Reading assets · step 2 of 9 · started 22:00');
  });
  it('words a job that is starting or stopping', () => {
    expect(jobLine(job({ status: 'Starting', stage: null }), new Date(), TZ)).toBe('Starting the import machine…');
    expect(jobLine(job({ status: 'Stopping' }), new Date(), TZ)).toBe('Stopping… whatever was saved stays.');
  });
  it('words the end of a check, an import, a failure and a stop', () => {
    expect(jobLine(job({ kind: 'Check', status: 'Done', warnings: 41 }), new Date(), TZ)).toBe('Passed · 41 warnings');
    expect(jobLine(job({ status: 'Done', warnings: 1 }), new Date(), TZ)).toBe('Imported · 1 warning');
    expect(jobLine(job({ status: 'Done', warnings: 0 }), new Date(), TZ)).toBe('Imported');
    expect(jobLine(job({ status: 'Failed', error: "The import machine didn't start. Try again." }), new Date(), TZ)).toBe("Failed: The import machine didn't start. Try again.");
    expect(jobLine(job({ status: 'Stopped' }), new Date(), TZ)).toBe('Stopped');
  });
});

describe('nightNote', () => {
  it('names the start time in the night window\'s own time zone', () => {
    expect(nightNote('2026-12-01T20:00:00Z', TZ)).toBe('Large import: waits for the night window, starts at 22:00');
    expect(nightNote('2026-06-01T19:00:00Z', TZ)).toBe('Large import: waits for the night window, starts at 22:00'); // Cairo summer time
  });
});

describe('importBlocker', () => {
  it('is the server\'s own words when it gives them', () => {
    for (const text of [AlreadyQueued, CheckFirst, NotWritable, AlreadyLive, HasWorkData, 'This import needs about 3.1 GB; the database has 2.0 GB left under its limit.']) {
      expect(importBlocker(view({ importBlocker: text }))).toBe(text);
    }
  });
  it('is null when the server sees no reason', () => { expect(importBlocker(view())).toBeNull(); });
  it('asks for a backup when there is none ready, and for a check when none passed (even from an older server)', () => {
    expect(importBlocker(view({ backup: null }))).toBe(ChooseBackup);
    expect(importBlocker(view({ backup: { ...view().backup!, status: 'Uploading' } }))).toBe(ChooseBackup);
    expect(importBlocker(view({ lastCheck: null }))).toBe(CheckFirst);
    expect(importBlocker(view({ lastCheck: job({ kind: 'Check', status: 'Failed' }) }))).toBe(CheckFirst);
  });
  it('carries the exact console copy', () => {
    expect(ChooseBackup).toBe('Choose a SQL Server backup (.bak) of up to 15 GB.');
    expect(CheckFirst).toBe('Check this backup first.');
    expect(NotWritable).toBe('This client is read-only or suspended, so nothing can be imported.');
    expect(AlreadyLive).toBe('This client is live, so 4CSQL imports are closed.');
    expect(HasWorkData).toBe("This client already holds work data, so a 4CSQL import can't start here. Use a new organization.");
    expect(AlreadyQueued).toBe('A check or import is already waiting or running for this client.');
  });
});

describe('the backup and check lines', () => {
  it('describes the ready backup and when it is removed (7 days after it was ready)', () => {
    expect(backupLine(view().backup!, TZ)).toBe('MEG.bak · 2.6 GB · uploaded 1 Dec 2026, 09:12 by Mohamed · removed on 8 Dec 2026');
  });
  it('describes one still being uploaded', () => {
    expect(backupLine({ ...view().backup!, status: 'Uploading', readyAt: null }, TZ)).toMatch(/^MEG\.bak · 2\.6 GB · upload started .* by Mohamed$/);
  });
  it('describes a passed check with what it adds and the room left', () => {
    expect(checkLine(view())).toBe('Passed 1 Dec 2026, 09:40 · 41 warnings · adds about 0.5 GB (database: 1.2 of 9 GB)');
  });
  it('says so when there is no check, and shows a failed one by its reason', () => {
    expect(checkLine(view({ lastCheck: null }))).toBe('Not checked yet');
    expect(checkLine(view({ lastCheck: job({ kind: 'Check', status: 'Failed', error: "This file isn't a SQL Server backup.", finishedAt: '2026-12-01T07:40:00Z' }) }))).toBe("Failed: This file isn't a SQL Server backup.");
  });
});

describe('open jobs', () => {
  it('are the ones waiting or running', () => {
    expect(['Queued', 'Waiting', 'Starting', 'Running', 'Stopping'].every((s) => isOpen(job({ status: s as LegacyJob['status'] })))).toBe(true);
    expect(['Done', 'Failed', 'Stopped'].some((s) => isOpen(job({ status: s as LegacyJob['status'] })))).toBe(false);
  });
});

describe('the report', () => {
  const report = { counts: { workOrders: { created: 10, updated: 2 }, assets: { created: 5, updated: 0 } }, warnings: Array.from({ length: 250 }, (_, i) => `Warning ${i + 1}`), legacyVersion: '9.1', seconds: 3120, measuredMb: 512 };
  it('lists the counts in name order with a total', () => {
    expect(countRows(report.counts)).toEqual([{ kind: 'assets', created: 5, updated: 0 }, { kind: 'workOrders', created: 10, updated: 2 }]);
  });
  it('shows the first 200 warnings, and the whole list for the download', () => {
    expect(warningsShown(report.warnings)).toHaveLength(200);
    expect(warningsFile(report.warnings).split('\n')).toHaveLength(250);
    expect(warningsFile(report.warnings).startsWith('Warning 1\n')).toBe(true);
  });
});

// ---- Live link and shadow sync (0.45.0) ----
type Report = NonNullable<LegacyJobDetail['report']>;
const KEYS = ['sites', 'locations', 'assets', 'people', 'requests', 'workOrders', 'openWorkOrders', 'pmSchedules', 'parts', 'stockOnHand', 'suppliers', 'purchaseOrders'];
const rowsOf = (differ: string[] = []) => KEYS.map((key) => ({ key, source: 10, cmx: differ.includes(key) ? 9 : 10, matches: !differ.includes(key) }));
const reportWith = (over: Partial<Report> = {}): Report => ({ counts: {}, warnings: [], legacyVersion: null, seconds: 1, comparison: rowsOf(), ...over });
const linkOf = (over: Partial<LegacyLinkView> = {}): LegacyLinkView => ({ saved: true, savedAt: '2026-12-08T10:00:00Z', savedBy: 'Mohamed', sharedFrom: null, lastTest: null, lastUsedAt: null, ...over });
const linkCheck = (over: Partial<LegacyJob> = {}): LegacyJob => job({ id: 'lc', kind: 'Check', status: 'Done', backupId: null, linkId: 'l1', createdAt: '2026-12-08T11:00:00Z', ...over });
const syncJob = (over: Partial<LegacyJobDetail> = {}): LegacyJobDetail => ({ ...job({ id: 's1', kind: 'Sync', status: 'Done', backupId: null, linkId: 'l1', startedBy: 'Nightly sync', createdAt: '2026-12-09T20:00:00Z' }), ...over });

describe('comparisonRows', () => {
  it('keeps the 12 keys in their fixed order with English labels, whatever order the report has them in', () => {
    const shuffled = reportWith({ comparison: [...rowsOf()].reverse() });
    const rows = comparisonRows(shuffled);
    expect(rows.map((r) => r.key)).toEqual(KEYS);
    expect(COMPARISON_KEYS).toEqual(KEYS);
    expect(rows.map((r) => r.label)).toEqual(['Sites', 'Locations', 'Assets', 'People', 'Work requests', 'Work orders', 'Open work orders', 'PM schedules', 'Parts', 'Stock on hand', 'Suppliers', 'Purchase orders']);
    expect(rows[0]).toEqual({ key: 'sites', label: 'Sites', source: 10, cmx: 10, matches: true });
  });
  it('is empty for a report without a comparison (an import before 0.45.0)', () => {
    expect(comparisonRows({ ...reportWith(), comparison: undefined })).toEqual([]);
  });
});

describe('heldLines', () => {
  it('words each reason and says how many were not removed', () => {
    const held = [
      { kind: 'Requests', wouldRemove: 15, reason: 'empty' }, { kind: 'Assets', wouldRemove: 3, reason: 'skipped' },
      { kind: 'Parts', wouldRemove: 40, reason: 'tooMany' }, { kind: 'Suppliers', wouldRemove: 2, reason: 'inUse' },
    ];
    expect(heldLines(reportWith({ held }))).toEqual([
      "Requests: 15 not removed (4CSQL returned none)", "Assets: 3 not removed (4CSQL couldn't be read)",
      'Parts: 40 not removed (more than 10 % at once)', 'Suppliers: 2 not removed (other records still use them)',
    ]);
  });
  it('is empty when nothing was held back', () => {
    expect(heldLines(reportWith())).toEqual([]);
    expect(heldLines(reportWith({ held: [] }))).toEqual([]);
  });
});

describe('goLiveWarning', () => {
  const view = (syncs: LegacyJobDetail[]) => ({ syncs });
  it('is null when only the stock differs', () => {
    expect(goLiveWarning(view([syncJob({ report: reportWith({ comparison: rowsOf(['stockOnHand']) }) })]))).toBeNull();
  });
  it('names the rows that differ, in the fixed order', () => {
    expect(goLiveWarning(view([syncJob({ report: reportWith({ comparison: rowsOf(['assets', 'requests', 'stockOnHand']) }) })])))
      .toBe("The last sync's comparison differs on: Assets, Work requests.");
  });
  it('is null when the last sync matches, and when there is no finished sync or no report', () => {
    expect(goLiveWarning(view([syncJob({ report: reportWith() })]))).toBeNull();
    expect(goLiveWarning(view([]))).toBeNull();
    expect(goLiveWarning(view([syncJob({ report: undefined })]))).toBeNull();
    expect(goLiveWarning(view([syncJob({ status: 'Failed', report: reportWith({ comparison: rowsOf(['assets']) }) })]))).toBeNull();
  });
  it('reads the newest Done sync, not an older one or a failed newer one', () => {
    const older = syncJob({ id: 's0', createdAt: '2026-12-08T20:00:00Z', report: reportWith({ comparison: rowsOf(['parts']) }) });
    const newer = syncJob({ id: 's1', createdAt: '2026-12-09T20:00:00Z', report: reportWith() });
    const failed = syncJob({ id: 's2', status: 'Failed', createdAt: '2026-12-10T20:00:00Z', report: undefined });
    expect(goLiveWarning(view([failed, newer, older]))).toBeNull();
    expect(goLiveWarning(view([failed, older]))).toBe("The last sync's comparison differs on: Parts.");
  });
});

describe('canStartShadow', () => {
  const v = (over: Partial<DataImportView> = {}): DataImportView => view({ link: linkOf(), linkCheck: linkCheck(), shadow: null, ...over });
  it('needs a Done check of the link made after the link was saved', () => {
    expect(canStartShadow(v())).toBe(true);
    expect(canStartShadow(v({ linkCheck: null }))).toBe(false);
    expect(canStartShadow(v({ linkCheck: linkCheck({ createdAt: '2026-12-08T09:00:00Z' }) }))).toBe(false); // before savedAt
    expect(canStartShadow(v({ linkCheck: linkCheck({ status: 'Failed' }) }))).toBe(false);
    expect(canStartShadow(v({ linkCheck: linkCheck({ status: 'Running' }) }))).toBe(false);
  });
  it('is false without a link of its own, while on, or while a job is open', () => {
    expect(canStartShadow(v({ link: linkOf({ saved: false }) }))).toBe(false);
    expect(canStartShadow(v({ link: linkOf({ sharedFrom: { id: 'x', name: 'MEG' } }) }))).toBe(false);
    expect(canStartShadow(v({ shadow: { since: '2026-12-09T00:00:00Z', startedBy: 'Mohamed' } }))).toBe(false);
    expect(canStartShadow(v({ jobs: [job({ status: 'Running' })] }))).toBe(false);
    expect(canStartShadow(v({ syncs: [syncJob({ status: 'Running' })] }))).toBe(false);
    expect(canStartShadow(v({ wentLiveAt: '2026-12-09T00:00:00Z' }))).toBe(false);
  });
});

describe('the live link source', () => {
  it('asks for a check of the link first, and says Use Sync now while shadow sync is on', () => {
    const v = (over: Partial<DataImportView> = {}) => view({ link: linkOf(), linkCheck: linkCheck(), importBlocker: ChooseBackup, ...over });
    expect(linkImportBlocker(v())).toBeNull(); // the backup's own blocker (no backup) is not the link's
    expect(linkImportBlocker(v({ linkCheck: null, importBlocker: CheckFirst }))).toBe(LinkNotChecked);
    expect(linkImportBlocker(v({ shadow: { since: '2026-12-09T00:00:00Z', startedBy: 'M' } }))).toBe(UseSyncNow);
    expect(linkImportBlocker(v({ importBlocker: AlreadyQueued }))).toBe(AlreadyQueued);
  });
  it('lists the syncs newest first, at most 30, and words every kind of job', () => {
    const many = Array.from({ length: 35 }, (_, i) => syncJob({ id: `s${i}`, createdAt: new Date(Date.UTC(2026, 11, 1, 0, i)).toISOString() }));
    const listed = syncJobs({ syncs: many });
    expect(listed).toHaveLength(30);
    expect(listed[0].id).toBe('s34');
    expect(kindWord(syncJob())).toBe('4CSQL sync');
    expect(kindWord(job({ kind: 'TestLink' }))).toBe('Link test');
    expect(kindWord(linkCheck())).toBe('4CSQL check (live link)');
    expect(jobLine(syncJob(), new Date(), TZ)).toBe('Synced');
    expect(jobLine(job({ kind: 'TestLink', status: 'Done' }), new Date(), TZ)).toBe('The link works');
  });
  it('checks the form before asking, with the server\'s own words, and wants the password every time', () => {
    const ok = { server: 'db.example', port: '1433', database: 'FourC', login: 'reader', password: 'x' };
    expect(linkFormProblem(ok)).toBeNull();
    expect(linkFormProblem({ ...ok, server: ' ' })).toBe("Enter the 4CSQL server's address (up to 253 characters).");
    expect(linkFormProblem({ ...ok, port: '70000' })).toBe("Enter the port, from 1 to 65535 (1433 when it isn't changed).");
    expect(linkFormProblem({ ...ok, database: '' })).toBe("Enter the database's name (up to 128 characters).");
    expect(linkFormProblem({ ...ok, login: '' })).toBe('Enter the login (up to 128 characters).');
    expect(linkFormProblem({ ...ok, password: '' })).toBe('Enter the password (up to 128 characters).');
  });
  it('reads a typed value at once, so the form keeps working after the event is gone (0.45.0 blanked the console on the second key)', () => {
    const form = { server: '', port: '1433', database: '', login: '', password: '' };
    const updates: ((f: typeof form) => typeof form)[] = [];
    const event = { currentTarget: { value: '172.31.27.254' } as { value: string } | null };
    linkFieldChange((u) => updates.push(u), 'server')(event as { currentTarget: { value: string } });
    event.currentTarget = null; // what the browser does once the handler returns; React may run the update later
    expect(updates).toHaveLength(1);
    expect(updates[0](form)).toEqual({ ...form, server: '172.31.27.254' });
    expect(updates[0]({ ...form, login: 'reader' })).toEqual({ ...form, server: '172.31.27.254', login: 'reader' });
  });
  it('mirrors the server\'s refusal texts character for character', async () => {
    const { readFileSync } = await import('node:fs');
    const src = readFileSync(new URL('../../../server/FourC.Cmms.Api/Features/Migration/LegacyImportTexts.cs', import.meta.url), 'utf8');
    const mirror = await import('./dataImport');
    const text = (name: string) => src.match(new RegExp(`const string ${name} =\\s*"((?:[^"\\\\]|\\\\.)*)"`))?.[1].replace(/\\"/g, '"');
    for (const [c, server] of Object.entries({
      StopShadowFirst: 'StopShadowFirst', UseSyncNow: 'UseSyncNow', NoLink: 'NoLink', NotShadow: 'NotShadow', ShadowAlready: 'ShadowAlready', PracticeNoShadow: 'PracticeNoShadow',
      LinkNotChecked: 'LinkNotChecked', NeedsPractice: 'NeedsPractice', NoOwnLink: 'NoOwnLink', LinkFromSelf: 'LinkFromSelf', LinkChangedMeanwhile: 'LinkChangedMeanwhile',
      EnterServer: 'EnterServer', EnterPort: 'EnterPort', EnterDatabase: 'EnterDatabase', EnterLogin: 'EnterLogin', EnterPassword: 'EnterPassword',
      LinkUnreachable: 'LinkUnreachable', LinkLoginFailed: 'LinkLoginFailed', LinkTls: 'LinkTls', LinkCanWrite: 'LinkCanWrite', LinkGone: 'LinkGone',
    })) {
      expect(text(server), server).toBeTruthy();
      expect((mirror as Record<string, unknown>)[c], c).toBe(text(server));
    }
  });
});

describe('submitLink (what the link form keeps after Save)', () => {
  const typed = { server: 'db.example', port: '1433', database: 'FourCDB', login: 'sa', password: 'p' };
  const NEW = { server: '', port: '1433', database: '', login: '', password: '' };
  it('keeps every typed value when the server refuses the save', async () => {
    const r = await submitLink(typed, async () => false);
    expect(r).toEqual({ problem: null, form: typed });
  });
  it('clears the form once the save worked', async () => {
    const r = await submitLink(typed, async () => true);
    expect(r).toEqual({ problem: null, form: NEW });
  });
  it('keeps the form and sends nothing when a field is missing', async () => {
    let sent = false;
    const r = await submitLink({ ...typed, password: '' }, async () => { sent = true; return true; });
    expect(sent).toBe(false);
    expect(r.problem).not.toBeNull();
    expect(r.form.server).toBe('db.example');
  });
});
