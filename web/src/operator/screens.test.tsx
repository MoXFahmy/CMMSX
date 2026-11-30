import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { DeletionCard } from './DeletionsPage';
import { DELETE_TIMED_OUT, EXPORT_FIRST, canDelete, recentExport } from './DeleteClientModal';
import { barHeights } from './History';
import { changeLines } from './LogTable';
import { RESET_WARNING, operatorStatus } from './OperatorsPage';
import { downloadPath, exportBusy } from './ClientPage';
import type { ClientExport, DeletionRecord } from './clients';

const record = (over: Partial<DeletionRecord> = {}): DeletionRecord => ({
  id: '0198-abcd', clientId: '0193f1c2-7d4e-7a8b-9c0d-1e2f3a4b5c6d', clientName: 'Acme Ltd', slug: 'acme', clientCreatedAt: '2025-01-01T00:00:00Z', deletedAt: '2026-03-01T10:00:00Z', deletedBy: 'Sam',
  counts: { assets: 12, workOrders: 0 }, exportId: 'e1', skippedExportReason: null, databaseCopiesGoneBy: '2027-03-01', londonFileVersionsGoneBy: '2026-05-30',
  filesNotDeleted: 0, irelandPurgedAt: null, irelandPurgedBy: null, ...over,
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
