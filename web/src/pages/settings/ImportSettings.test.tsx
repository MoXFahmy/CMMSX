import { describe, expect, it } from 'vitest';
import '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import type { LegacyImport } from '@/api/types';
import { renderHtml } from '@/test/render';
import { LegacyImportsList, LegacyReportView, legacyWarnings } from './ImportSettings';

const job = (over: Partial<LegacyImport> = {}): LegacyImport => ({
  id: 'j1', status: 'Done', startedBy: 'CWorks (Sam Support)', startedAt: '2026-11-30T21:00:00Z', finishedAt: '2026-11-30T21:20:00Z',
  counts: { Asset: { created: 120, updated: 3 }, Part: { created: 40, updated: 0 } }, warnings: ['Part P-1 had no unit'], warningCount: 1, ...over,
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
