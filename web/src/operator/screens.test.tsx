import { describe, expect, it } from 'vitest';
import { renderToStaticMarkup } from 'react-dom/server';
import { MantineProvider } from '@mantine/core';
import { renderHtml, renderSeeded } from '@/test/render';
import { UseLinkConfirm, shareQuestion } from './LiveLink';
import { DeletionCard, deletionProgress } from './DeletionsPage';
import { DataImportBody } from './DataImportSection';
import type { DataImportView, LegacyJob, LegacyJobDetail, LegacyLinkView } from './dataImport';
import { DELETE_TIMED_OUT, EXPORT_FIRST, canDelete, recentExport } from './DeleteClientModal';
import { barHeights } from './History';
import { changeLines } from './LogTable';
import { RESET_WARNING, operatorStatus } from './OperatorsPage';
import { Admins, CLEAR_NETWORKS_NOTE, PracticeSwitch, RESET_TWO_STEP_NOTE, downloadPath, exportBusy } from './ClientPage';
import type { ClientDetail, ClientExport, DeletionRecord } from './clients';

const record = (over: Partial<DeletionRecord> = {}): DeletionRecord => ({
  id: '0198-abcd', clientId: '0193f1c2-7d4e-7a8b-9c0d-1e2f3a4b5c6d', clientName: 'Acme Ltd', slug: 'acme', clientCreatedAt: '2025-01-01T00:00:00Z', deletedAt: '2026-03-01T10:00:00Z', deletedBy: 'Sam',
  counts: { assets: 12, workOrders: 0 }, exportId: 'e1', skippedExportReason: null, databaseCopiesGoneBy: '2027-03-01', londonFileVersionsGoneBy: '2026-05-30',
  filesNotDeleted: 0, irelandPurgedAt: null, irelandPurgedBy: null, completedAt: '2026-03-01T10:05:00Z', rowsTotal: 120, rowsDeleted: 120, ...over,
});
const exp = (over: Partial<ClientExport>): ClientExport => ({ id: 'e', requestedAt: '2026-03-01T00:00:00Z', requestedBy: 'CWorks', status: 'Ready', size: 10, readyAt: '2026-03-01T00:30:00Z', expiresAt: null, downloadedAt: null, ...over });

describe('deletion record', () => {
  it('shows the client id in the purge command (never the record id), the dry-run note, the dates and Mark as purged for Owners', () => {
    const html = renderHtml(<DeletionCard record={record()} canMark />);
    expect(html).toContain('Ireland file copies: waiting for purge');
    expect(html).toContain('Client id');
    expect(html).toContain('deploy/aws/dr-purge-org.sh 0193f1c2-7d4e-7a8b-9c0d-1e2f3a4b5c6d');
    expect(html).not.toContain('dr-purge-org.sh 0198-abcd');
    expect(html).toContain('dry run');
    expect(html).toContain('--yes');
    expect(html).toContain('Mark as purged');
    expect(html).toContain('1 Mar 2027');
    expect(html).toContain('30 May 2026');
    expect(html).not.toContain('not deleted from storage');
  });

  it('links the certificate of a finished deletion, and none while it is still running', () => {
    expect(renderHtml(<DeletionCard record={record()} canMark={false} />)).toContain('href="/operator/deletions/0198-abcd/certificate"');
    const running = renderHtml(<DeletionCard record={record({ completedAt: null, rowsDeleted: 5 })} canMark />);
    expect(running).not.toContain('/certificate');
  });

  it('hides Mark as purged from Support, and says how many files were not deleted', () => {
    const html = renderHtml(<DeletionCard record={record({ filesNotDeleted: 3 })} canMark={false} />);
    expect(html).not.toContain('Mark as purged');
    expect(html).toContain('3 files were not deleted from storage');
  });

  it('shows a purged record as purged, with no command', () => {
    const html = renderHtml(<DeletionCard record={record({ irelandPurgedAt: '2026-03-05T09:00:00Z', irelandPurgedBy: 'Lee' })} canMark />);
    expect(html).toContain('purged');
    expect(html).toContain('Lee');
    expect(html).not.toContain('dr-purge-org.sh');
    expect(html).not.toContain('Mark as purged');
  });
});

describe('deleting a client', () => {
  it('needs the name typed (any letter case) and an export or the tick with a reason', () => {
    const c = { name: 'Acme Ltd' };
    expect(canDelete(c, 'acme ltd ', true, false, '')).toBe(true);
    expect(canDelete(c, 'Acme', true, false, '')).toBe(false);
    expect(canDelete(c, 'Acme Ltd', false, false, '')).toBe(false);
    expect(canDelete(c, 'Acme Ltd', false, true, '')).toBe(false);
    expect(canDelete(c, 'Acme Ltd', false, true, 'Client asked us to')).toBe(true);
  });

  it('relies only on an export that finished in the last 30 days', () => {
    const now = Date.parse('2026-03-31T00:00:00Z');
    expect(recentExport([exp({ readyAt: '2026-03-01T00:30:00Z' })], now)?.id).toBe('e');
    expect(recentExport([exp({ readyAt: '2026-02-20T00:00:00Z' }), exp({ id: 'n', status: 'Queued', readyAt: null })], now)).toBeNull();
  });

  it('carries the copy the brief asks for', () => {
    expect(EXPORT_FIRST).toBe('Export the data first, or tick “Delete without an export” and give a reason.');
    expect(DELETE_TIMED_OUT).toMatch(/Deletions list/);
  });
});

describe('small pieces', () => {
  it('draws bars relative to the largest month, missing months as nothing', () => {
    expect(barHeights([null, 5, 10])).toEqual([0, 50, 100]);
    expect(barHeights([0, 0])).toEqual([0, 0]);
  });
  it('writes log changes as from → to', () => {
    expect(changeLines({ endsOn: { from: '2026-03-01', to: null }, slug: 'acme' })).toEqual(['endsOn: 2026-03-01 → none', 'slug: acme']);
    expect(changeLines(null)).toEqual([]);
  });
  it('words an operator\'s status', () => {
    const o = { isActive: true, setUp: true, setupLinkExpires: null, locked: false, lastSignInAt: null };
    expect(operatorStatus({ ...o, isActive: false })).toBe('Inactive');
    expect(operatorStatus({ ...o, setUp: false })).toBe('Setup link not sent');
    expect(operatorStatus({ ...o, locked: true })).toMatch(/Locked/);
    expect(operatorStatus(o)).toBe('Never signed in');
  });
  it('tells an operator what Reset sign-in does', () => {
    expect(RESET_WARNING).toMatch(/password/);
    expect(RESET_WARNING).toMatch(/authenticator/);
    expect(RESET_WARNING).toMatch(/setup link/);
  });
  it('links the export download to the same origin and knows when an export is still being built', () => {
    expect(downloadPath('c', 'e')).toBe('/api/operator/clients/c/exports/e/download');
    expect(exportBusy(exp({ status: 'Running' }))).toBe(true);
    expect(exportBusy(exp({ status: 'Ready' }))).toBe(false);
  });
});


describe('a deletion still running (0.29.7)', () => {
  const running = record({ completedAt: null, rowsTotal: 1200, rowsDeleted: 300 });
  it('says how far it is until it completes', () => {
    expect(deletionProgress(running)).toBe('Deleting… 300 of 1,200 records');
    expect(deletionProgress(record())).toBeNull();
  });
  it('shows the progress, and no purge command or Mark as purged yet', () => {
    const html = renderHtml(<DeletionCard record={running} canMark />);
    expect(html).toContain('Deleting… 300 of 1,200 records');
    expect(html).not.toContain('dr-purge-org.sh');
    expect(html).not.toContain('Mark as purged');
  });
  it('shows a completed deletion as before', () => {
    const html = renderHtml(<DeletionCard record={record()} canMark />);
    expect(html).not.toContain('Deleting…');
    expect(html).toContain('dr-purge-org.sh');
  });
});

describe('the Data import section (0.29.7)', () => {
  const check: LegacyJob = {
    id: 'j0', kind: 'Check', status: 'Done', backupId: 'b1', startedBy: 'Mohamed', createdAt: '2026-12-01T07:00:00Z', notBefore: null, startedAt: '2026-12-01T07:16:00Z', heartbeatAt: null,
    finishedAt: '2026-12-01T07:40:00Z', stage: null, step: 0, steps: 9, done: 0, total: 0, measuredMb: 512, error: null, warnings: 41,
  };
  const view = (over: Partial<DataImportView> = {}): DataImportView => ({
    setupSince: '2026-12-01T07:00:00Z', wentLiveAt: null,
    backup: { id: 'b1', fileName: 'MEG.bak', bytes: 2.6 * 1024 ** 3, status: 'Ready', uploadedBy: 'Mohamed', startedAt: '2026-12-01T07:00:00Z', readyAt: '2026-12-01T07:12:00Z' },
    lastCheck: check, jobs: [check], databaseMb: 1229, limitMb: 9216, nightStart: '22:00', nightEnd: '06:00', nightTimeZone: 'Africa/Cairo', largeMb: 200, importBlocker: null, ...over,
  });
  const render = (v: DataImportView, owner: boolean) => renderHtml(<DataImportBody clientId="c1" clientName="MEG Engineering" view={v} owner={owner} onChanged={async () => {}} />);

  it('shows the backup, check, Import, Excel, history and Go live to an Owner', () => {
    const html = render(view(), true);
    expect(html).toContain('Data import');
    expect(html).toContain('MEG.bak · 2.6 GB');
    expect(html).toContain('Passed 1 Dec 2026, 09:40 · 41 warnings · adds about 0.5 GB (database: 1.2 of 9 GB)');
    expect(html).toContain('Upload another');
    expect(html).toContain('Remove now');
    expect(html).toContain('Check again');
    expect(html).toContain('Import into MEG Engineering');
    expect(html).toContain('Download template');
    expect(html).toContain('Check a workbook');
    expect(html).toContain('Import a workbook');
    expect(html).toContain('History');
    expect(html).toContain('4CSQL check');
    expect(html).toContain('Report');
    expect(html).toContain('Go live');
    expect(html).toContain('Being set up since');
  });

  it('gives Support the section, the progress and the reports, and none of the buttons', () => {
    const html = render(view(), false);
    expect(html).toContain('MEG.bak · 2.6 GB');
    expect(html).toContain('History');
    expect(html).toContain('Report');
    for (const word of ['Upload', 'Remove now', 'Check again', 'Import into', 'Download template', 'Check a workbook', 'Import a workbook', 'Go live', 'Stop']) expect(html).not.toContain(word);
  });

  it('disables Import with the server\'s reason beside it', () => {
    const html = render(view({ importBlocker: 'This client is live, so 4CSQL imports are closed.' }), true);
    expect(html).toContain('This client is live, so 4CSQL imports are closed.');
    expect(html).toMatch(/<button[^>]*disabled[^>]*>(?:(?!<\/button>)[^])*Import into MEG Engineering/);
  });

  it('shows a running job with its progress and a Stop button, and holds Go live back', () => {
    const running: LegacyJob = { ...check, id: 'j2', kind: 'Import', status: 'Running', stage: 'Importing work orders', step: 5, done: 120000, total: 290225, finishedAt: null, startedAt: '2026-12-01T20:00:00Z', warnings: null };
    const html = render(view({ jobs: [running, check], importBlocker: 'A check or import is already waiting or running for this client.' }), true);
    expect(html).toContain('Importing work orders · 120,000 of 290,225 · started 22:00');
    expect(html).toContain('Stop');
    expect(html).toMatch(/<button[^>]*disabled[^>]*>(?:(?!<\/button>)[^])*Go live/);
  });

  it('holds the Excel workbook back while a 4CSQL check or import is waiting or running', () => {
    const disabled = (label: string) => new RegExp(`<button[^>]*disabled[^>]*>(?:(?!<\\/button>)[^])*${label}`);
    const queued: LegacyJob = { ...check, id: 'j3', kind: 'Import', status: 'Queued', startedAt: null, finishedAt: null, warnings: null };
    const busy = render(view({ jobs: [queued, check] }), true);
    expect(busy).toMatch(disabled('Check a workbook'));
    expect(busy).toMatch(disabled('Import a workbook'));
    // With nothing open, both work.
    const idle = render(view(), true);
    expect(idle).not.toMatch(disabled('Check a workbook'));
    expect(idle).not.toMatch(disabled('Import a workbook'));
  });

  it('has no Go live for a client that is not being set up, and says when it went live', () => {
    const html = render(view({ setupSince: null, wentLiveAt: '2026-12-05T10:00:00Z' }), true);
    expect(html).not.toContain('Go live</');
    expect(html).toContain('Went live');
  });

  it('asks for a backup when there is none', () => {
    const html = render(view({ backup: null, lastCheck: null, jobs: [], importBlocker: 'Choose a SQL Server backup (.bak) of up to 15 GB.' }), true);
    expect(html).toContain('Upload backup');
    expect(html).toContain('Choose a SQL Server backup (.bak) of up to 15 GB.');
  });
});

describe('file pickers (0.29.7)', () => {
  it('clears every FileButton as soon as its file is read, so the same file can be picked again', async () => {
    const { readFileSync } = await import('node:fs');
    const src = readFileSync(new URL('./DataImportSection.tsx', import.meta.url), 'utf8');
    const pickers = src.match(/<FileButton\b.*?accept=/g) ?? [];
    expect(pickers).toHaveLength(3);
    for (const tag of pickers) {
      const ref = tag.match(/resetRef=\{(\w+)\}/)?.[1];
      expect(ref, tag).toBeTruthy();
      expect(tag).toContain(`${ref}.current?.()`);
    }
  });
});

describe('recovery actions (0.30.0)', () => {
  const client = { id: 'c1', admins: [{ id: 'a1', fullName: 'Amal Admin', email: 'amal@example.test', invited: false, lastSignInAt: null }] } as unknown as ClientDetail;

  it('offers Reset two-step to an Owner only, beside Sign out everywhere', () => {
    expect(renderHtml(<Admins client={client} owner onChanged={async () => {}} />)).toContain('Reset two-step');
    const support = renderHtml(<Admins client={client} onChanged={async () => {}} />);
    expect(support).not.toContain('Reset two-step');
    expect(support).toContain('Sign out everywhere');
  });

  it('says what each action does before it runs', () => {
    expect(RESET_TWO_STEP_NOTE).toContain('Their password stays');
    expect(RESET_TWO_STEP_NOTE).toContain('CWorks support');
    expect(CLEAR_NETWORKS_NOTE).toContain('sign in from anywhere again at once');
  });
});


describe('the live link and shadow sync (0.45.0)', () => {
  const link: LegacyLinkView = { saved: true, savedAt: '2026-12-08T10:00:00Z', savedBy: 'Mohamed', sharedFrom: null, lastTest: { id: 't1', status: 'Done', createdAt: '2026-12-08T10:05:00Z', finishedAt: '2026-12-08T10:06:00Z', error: null, facts: { sqlVersion: '15.0.2000', edition: 'Standard', database: 'FourCDB', sizeMb: 2048, legacyVersion: '9.4', snapshot: true } }, lastUsedAt: '2026-12-08T11:00:00Z' };
  const job = (over: Partial<LegacyJob>): LegacyJob => ({
    id: 'j', kind: 'Check', status: 'Done', backupId: null, linkId: 'l1', startedBy: 'Mohamed', createdAt: '2026-12-08T11:00:00Z', notBefore: null, startedAt: '2026-12-08T11:00:00Z', heartbeatAt: null,
    finishedAt: '2026-12-08T11:10:00Z', stage: null, step: 0, steps: 9, done: 0, total: 0, measuredMb: 512, error: null, warnings: 0, ...over,
  });
  const linkCheck = job({ id: 'lc' });
  const sync = (i: number, over: Partial<LegacyJob> = {}) => job({ id: `s${i}`, kind: 'Sync', startedBy: i % 2 ? 'Nightly sync' : 'Mohamed', createdAt: `2026-12-0${i}T20:00:00Z`, startedAt: `2026-12-0${i}T20:00:00Z`, finishedAt: `2026-12-0${i}T20:30:00Z`, ...over });
  const view = (over: Partial<DataImportView> = {}): DataImportView => ({
    setupSince: null, wentLiveAt: null, backup: null, lastCheck: null, jobs: [], databaseMb: 1229, limitMb: 9216, nightStart: '22:00', nightEnd: '06:00', nightTimeZone: 'Africa/Cairo', largeMb: 200,
    importBlocker: 'Choose a SQL Server backup (.bak) of up to 15 GB.', link, linkCheck, shadow: null, ...over,
  });
  const render = (v: DataImportView, owner: boolean, practice = false) => renderHtml(<DataImportBody clientId="c1" clientName="OFOQ Midar" view={v} owner={owner} practice={practice} onChanged={async () => {}} />);

  it('gives an Owner the form with an empty password field, Test link and Remove', () => {
    const html = render(view(), true);
    expect(html).toContain('Live link');
    for (const word of ['Server', 'Port', 'Database', 'Login', 'Password', 'Save', 'Test link', 'Remove']) expect(html).toContain(word);
    expect(html).toContain('Saved. Type it again with any change.');
    expect(html).toContain('value="1433"');
    expect(html).toContain('FourCDB'); // the latest test's facts, Owner only
    expect(html).toContain('Last test: passed 8 Dec 2026, 12:06');
  });

  it('keeps Save enabled and Remove disabled while a shadow sync is on', () => {
    const on = render(view({ shadow: { since: '2026-12-01T10:00:00Z', startedBy: 'Mohamed' } }), true);
    expect(on).not.toMatch(/<button[^>]*disabled[^>]*>(<span[^>]*>)*Save/);
    expect(on).toMatch(/<button[^>]*disabled[^>]*>(<span[^>]*>)*Remove/);
    expect(on).toContain('Shadow sync uses the saved link from the next sync.');
    const off = render(view(), true);
    expect(off).not.toMatch(/<button[^>]*disabled[^>]*>(<span[^>]*>)*Save/);
    expect(off).not.toContain('Shadow sync uses the saved link');
  });

  it('never puts a saved password (or any link detail) into the form', () => {
    const html = render(view(), true);
    expect(html).not.toMatch(/<input[^>]*type="password"[^>]*value="[^"]/);
    expect(html).not.toContain('value="db.');
    const fresh = render(view({ link: { ...link, saved: false, savedAt: null, savedBy: null, lastTest: null, lastUsedAt: null } }), true);
    expect(fresh).not.toContain('Saved. Type it again with any change.');
    expect(fresh).not.toContain('Test link');
  });

  it('shows the link\'s failed test with its error', () => {
    const html = render(view({ link: { ...link, lastTest: { ...link.lastTest!, status: 'Failed', error: '4CSQL refused the login. Check the login and password saved in the link.', facts: undefined } } }), true);
    expect(html).toContain('4CSQL refused the login. Check the login and password saved in the link.');
  });

  it('tells Support only that a link is saved and when it was last used: no inputs, no buttons, no facts', () => {
    const html = render(view(), false);
    expect(html).toContain('A live link is saved (8 Dec 2026). Last used: 8 Dec 2026.');
    for (const word of ['Test link', 'Save', 'Password', 'Server', 'FourCDB', '15.0.2000', 'Mohamed']) expect(html).not.toContain(word);
    expect(html).not.toMatch(/<input/);
    expect(html).not.toMatch(/<button/);
  });

  it('tells Support when the link was never used', () => {
    expect(render(view({ link: { ...link, lastUsedAt: null } }), false)).toContain('A live link is saved (8 Dec 2026). Last used: never.');
  });

  it('shows a practice client "Use the link of" with a client choice instead of the form', () => {
    const html = render(view({ link: { ...link, saved: false, savedAt: null, savedBy: null, lastTest: null, lastUsedAt: null } }), true, true);
    expect(html).toContain('Use the link of');
    for (const word of ['Password', 'Port', 'Login']) expect(html).not.toContain(word);
    expect(html).not.toContain('Start shadow sync');
  });

  it('names the link a practice client uses', () => {
    const html = render(view({ link: { ...link, sharedFrom: { id: 'c9', name: 'OFOQ Midar' } } }), true, true);
    expect(html).toContain('Using the link of OFOQ Midar');
  });

  it('asks before Use this link every time, naming both clients (M14-7)', () => {
    expect(shareQuestion('OFOQ Practice', 'OFOQ Midar', false)).toBe('OFOQ Practice will use the live link of OFOQ Midar. Continue?');
    expect(shareQuestion('OFOQ Practice', 'OFOQ Midar', true)).toBe('OFOQ Practice will use the live link of OFOQ Midar. The link saved for OFOQ Practice is deleted. Continue?');
    // The modal as it opens (env="test" renders it in place): the question, Cancel and the confirm; nothing is sent by showing it.
    let sent = 0;
    const ask = (hasOwn: boolean) => renderToStaticMarkup(
      <MantineProvider env="test">
        <UseLinkConfirm opened onClose={() => {}} clientName="OFOQ Practice" otherName="OFOQ Midar" hasOwn={hasOwn} onConfirm={async () => { sent++; }} />
      </MantineProvider>,
    );
    const first = ask(false);
    expect(first).toContain('OFOQ Practice will use the live link of OFOQ Midar. Continue?');
    expect(first).toContain('Use the link of OFOQ Midar');
    for (const word of ['Cancel', 'Use that link']) expect(first).toContain(word);
    const replacing = ask(true);
    expect(replacing).toContain('Replace OFOQ Practice&#x27;s own link');
    expect(replacing).toContain('The link saved for OFOQ Practice is deleted.');
    expect(sent).toBe(0);
    // Closed, it shows nothing; the page opens it only from Use this link.
    expect(renderToStaticMarkup(
      <MantineProvider env="test"><UseLinkConfirm opened={false} onClose={() => {}} clientName="OFOQ Practice" otherName="OFOQ Midar" hasOwn={false} onConfirm={async () => { sent++; }} /></MantineProvider>,
    )).not.toContain('Continue?');
    const page = render(view({ link: { ...link, saved: false, savedAt: null, savedBy: null, lastTest: null, lastUsedAt: null } }), true, true);
    expect(page).toContain('Use this link');
    expect(page).not.toContain('Continue?');
  });

  it('offers a Backup file / Live link choice for Check and Import, with the link as an option only once saved', () => {
    const html = render(view(), true);
    expect(html).toContain('Backup file');
    expect(html).toContain('Live link');
    const none = render(view({ link: { ...link, saved: false, savedAt: null, savedBy: null, lastTest: null, lastUsedAt: null } }), true);
    expect(none).toMatch(/<input[^>]*disabled[^>]*value="link"|<input[^>]*value="link"[^>]*disabled/);
  });

  it('offers Start shadow sync once the link is checked, and Support none of it', () => {
    const html = render(view(), true);
    expect(html).toContain('Start shadow sync');
    expect(html).not.toMatch(/<button[^>]*disabled[^>]*>(?:(?!<\/button>)[^])*Start shadow sync/);
    const unchecked = render(view({ linkCheck: null }), true);
    expect(unchecked).toMatch(/<button[^>]*disabled[^>]*>(?:(?!<\/button>)[^])*Start shadow sync/);
    expect(render(view(), false)).not.toContain('Start shadow sync');
  });

  it('shows a shadow client\'s controls, its state and the list of syncs', () => {
    const jobs = [sync(3), sync(2, { status: 'Failed', error: '4CSQL refused the login. Check the login and password saved in the link.' }), sync(1), linkCheck];
    const html = render(view({ shadow: { since: '2026-12-01T10:00:00Z', startedBy: 'Mohamed' }, jobs: [linkCheck], syncs: jobs.filter((j) => j.kind === 'Sync'), setupSince: '2026-12-01T10:00:00Z' }), true);
    expect(html).toContain('Shadow since 1 Dec 2026, 12:00, started by Mohamed');
    for (const word of ['Sync now', 'Sync now and apply removals', 'Final sync', 'Stop shadow sync']) expect(html).toContain(word);
    expect(html).not.toContain('Start shadow sync');
    expect(html).toContain('Nightly sync');
    expect(html).toContain('Failed: 4CSQL refused the login. Check the login and password saved in the link.');
    expect(html.match(/Synced/g)).toHaveLength(2);
  });

  it('lets Support see a shadow client\'s state and syncs, with no buttons to change them', () => {
    const html = render(view({ shadow: { since: '2026-12-01T10:00:00Z', startedBy: 'Mohamed' }, syncs: [sync(1)] }), false);
    expect(html).toContain('Shadow since 1 Dec 2026, 12:00, started by Mohamed');
    expect(html).toContain('Nightly sync');
    for (const word of ['Sync now', 'Final sync', 'Stop shadow sync', 'Start shadow sync']) expect(html).not.toContain(word);
  });

  it('shows the selected sync\'s report: counts with Removed, what was held, the comparison and the stock differences', () => {
    const report: NonNullable<LegacyJobDetail['report']> = {
      counts: { Asset: { created: 2, updated: 5, removed: 3 } }, warnings: [], legacyVersion: '9.4', seconds: 90, mirror: true,
      held: [{ kind: 'Work request', wouldRemove: 15, reason: 'empty' }],
      comparison: ['sites', 'assets', 'stockOnHand'].map((key) => ({ key, source: 5, cmx: key === 'assets' ? 4 : 5, matches: key !== 'assets' })),
      stockDiffs: [{ part: 'Bolt M8', stored: 10, cmx: 8, ledger: 8 }], stockDiffCount: 1,
    };
    const detail: LegacyJobDetail = { ...sync(1), report };
    const html = renderSeeded(
      <DataImportBody clientId="c1" clientName="OFOQ Midar" view={view({ shadow: { since: '2026-12-01T10:00:00Z', startedBy: 'Mohamed' }, syncs: [sync(1)] })} owner onChanged={async () => {}} />,
      [[['operator', 'data-import-job', 'c1', 's1'], detail]]);
    expect(html).toContain('Removed');
    expect(html).toContain('Work request: 15 not removed (4CSQL returned none)');
    expect(html).toContain('Assets');
    expect(html).toContain('Differs');
    expect(html).toContain('Bolt M8');
  });
});

describe('the Practice switch (0.45.0)', () => {
  it('is the Owner\'s, says what a practice copy is, and is off for Support', () => {
    const owner = renderHtml(<PracticeSwitch clientId="c1" practice={false} owner onChanged={async () => {}} />);
    expect(owner).toContain('Practice copy');
    expect(owner).toContain('type="checkbox"');
    expect(owner).toContain('sends no e-mail');
    const support = renderHtml(<PracticeSwitch clientId="c1" practice owner={false} onChanged={async () => {}} />);
    expect(support).toContain('Practice copy');
    expect(support).not.toContain('type="checkbox"');
  });
});
