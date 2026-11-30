import { describe, expect, it } from 'vitest';
import {
  AlreadyLive, AlreadyQueued, CheckFirst, ChooseBackup, HasWorkData, NotWritable, backupLine, checkLine, countRows, importBlocker, isOpen, jobLine, nightNote, warningsFile, warningsShown,
  type DataImportView, type LegacyJob,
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
