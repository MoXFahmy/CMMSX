import { describe, expect, it } from 'vitest';
import '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import type { LegacyImport } from '@/api/types';
import { renderHtml } from '@/test/render';
import { LegacyImportsList, LegacyReportView, ShadowSyncCard, legacyWarnings } from './ImportSettings';

const job = (over: Partial<LegacyImport> = {}): LegacyImport => ({
  id: 'j1', status: 'Done', startedBy: 'CWorks (Sam Support)', startedAt: '2026-11-30T21:00:00Z', finishedAt: '2026-11-30T21:20:00Z',
  kind: 'Import', counts: { Asset: { created: 120, updated: 3 }, Part: { created: 40, updated: 0 } }, warnings: ['Part P-1 had no unit'], warningCount: 1,
  comparison: [], stockDiffCount: 0, removed: 0, held: [], ...over,
});

describe('import settings lists 4CSQL imports with their report (0.29.7)', () => {
  it('lists each import with who ran it, its status and a Report button', () => {
    const html = renderHtml(<LegacyImportsList items={[job(), job({ id: 'j2', status: 'Failed', counts: {}, warnings: [], warningCount: 0 })]} />);
    expect(html).toContain('Moved from 4CSQL');
    expect(html).toContain('CWorks (Sam Support)');
    expect(html).toContain('Done');
    expect(html).toContain('Failed');
    expect(html.match(/>Report</g)).toHaveLength(2);
  });

  it('shows nothing at all for an organization that never moved from 4CSQL', () => {
    expect(renderHtml(<LegacyImportsList items={[]} />)).not.toContain('Moved from 4CSQL');
    expect(renderHtml(<LegacyImportsList items={undefined} />)).not.toContain('Moved from 4CSQL');
  });

  it('the report shows the counts and the warnings', () => {
    const html = renderHtml(<LegacyReportView job={job()} />);
    expect(html).toContain('Asset');
    expect(html).toContain('120');
    expect(html).toContain('Part P-1 had no unit');
  });

  it('shows the first 200 warnings and says how many more there are', () => {
    const warnings = Array.from({ length: 200 }, (_, i) => `Warning ${i}`);
    const many = job({ warnings, warningCount: 1234 });
    expect(legacyWarnings(many)).toEqual({ shown: warnings, more: 1034 });
    expect(legacyWarnings(job())).toEqual({ shown: ['Part P-1 had no unit'], more: 0 });
    expect(legacyWarnings(job({ warnings: Array.from({ length: 300 }, (_, i) => `W${i}`), warningCount: 300 }))).toMatchObject({ more: 100 });
    const html = renderHtml(<LegacyReportView job={many} />);
    expect(html).toContain('Warning 199');
    expect(html).toContain('1,034 more');
    expect(html).not.toContain('2 more');
  });

  it('has its words in both languages', () => {
    expect(en.import.legacy.title).toBe('Moved from 4CSQL');
    expect(en.import.legacy.report).toBe('Report');
    expect(ar.import.legacy.title).toBe('نُقلت من 4CSQL');
    expect(ar.import.legacy.report).toBe('التقرير');
  });
});

const KEYS = ['sites', 'locations', 'assets', 'people', 'requests', 'workOrders', 'openWorkOrders', 'pmSchedules', 'parts', 'stockOnHand', 'suppliers', 'purchaseOrders'];
const sync = (over: Partial<LegacyImport> = {}): LegacyImport => job({
  id: 's1', kind: 'Sync', startedBy: 'Nightly sync', startedAt: '2026-12-09T20:00:00Z', finishedAt: '2026-12-09T20:05:00Z',
  comparison: KEYS.map((key, i) => ({ key, source: 10 + i, cmx: key === 'parts' ? 12 : 10 + i, matches: key !== 'parts' })), stockDiffCount: 3, removed: 4,
  counts: { Asset: { created: 1, updated: 2, removed: 4 } },
  held: [{ kind: 'Part', wouldRemove: 7, reason: 'inUse' }, { kind: 'Site', wouldRemove: 2, reason: 'tooMany' }], ...over,
});

describe('the 4CSQL sync card (0.45.0)', () => {
  const shadow = { since: '2026-12-01T10:00:00Z', lastCopyAt: '2026-12-09T20:05:00Z' };
  const html = () => renderHtml(<ShadowSyncCard shadow={shadow} jobs={[sync(), job({ id: 'i1' })]} timeZone="Africa/Cairo" />);

  it('shows the card with the last copy and the sync as it ran', () => {
    const h = html();
    expect(h).toContain('4CSQL sync');
    expect(h).toContain('Last copy');
    expect(h).toContain('9 Dec 2026, 22:05'); // 20:05 UTC is 22:05 in Cairo
    expect(h).toContain('Nightly sync');
    expect(h).toContain('Done');
  });

  it('has the twelve comparison rows, labelled, and one Differs', () => {
    const h = html();
    for (const label of ['Sites', 'Locations', 'Assets', 'People', 'Work requests', 'Work orders', 'Open work orders', 'PM schedules', 'Parts', 'Stock on hand', 'Suppliers', 'Purchase orders'])
      expect(h).toContain(`>${label}<`);
    expect(h).toContain('In 4CSQL');
    expect(h).toContain('In CMX');
    expect(h.match(/>Differs</g)).toHaveLength(1);
    expect(h.match(/>Matches</g)).toHaveLength(11);
  });

  it('says how many parts the stock differs on, and what was removed and held', () => {
    const h = html();
    expect(h).toContain('Stock differs on 3 parts (warning only).');
    expect(h).toContain('Removed');
    expect(h).toContain('Kept: other records still use it');
    expect(h).toContain('Part');
  });

  it('does not list ordinary imports, shows no stock line when nothing differs, and shows nothing outside shadow', () => {
    const h = renderHtml(<ShadowSyncCard shadow={shadow} jobs={[sync({ stockDiffCount: 0, removed: 0, held: [] }), job({ id: 'i1', startedBy: 'CWorks (Sam Support)' })]} />);
    expect(h).not.toContain('Stock differs');
    expect(h).not.toContain('CWorks (Sam Support)');
    expect(renderHtml(<ShadowSyncCard shadow={null} jobs={[sync()]} />)).not.toContain('4CSQL sync');
  });

  it('before the first copy, says so instead of a time', () => {
    expect(renderHtml(<ShadowSyncCard shadow={{ since: shadow.since, lastCopyAt: null }} jobs={[]} />)).toContain('4CSQL sync');
  });

  it('has the words in both languages', () => {
    expect(en.import.legacy.sync.title).toBe('4CSQL sync');
    expect(ar.import.legacy.sync.title).toBe('المزامنة مع 4CSQL');
    expect(ar.import.legacy.sync.lastCopy).toBe('آخر نسخة');
    expect(ar.import.legacy.sync.inSource).toBe('في 4CSQL');
    expect(ar.import.legacy.sync.inCmx).toBe('في CMX');
    expect(ar.import.legacy.sync.matches).toBe('متطابق');
    expect(ar.import.legacy.sync.differs).toBe('مختلف');
    expect(ar.import.legacy.sync.stockDiffers).toBe('يختلف المخزون في {{count}} صنف (تنبيه فقط).');
    expect(ar.import.legacy.sync.held.inUse).toBe('أُبقي عليه: ما زالت سجلات أخرى تستخدمه');
    expect(en.import.legacy.sync.held.inUse).toBe('Kept: other records still use it');
  });
});
