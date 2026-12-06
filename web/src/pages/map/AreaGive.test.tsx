import { describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import '@/i18n';
import i18n from '@/i18n';
import type { BulkResult } from '@/components/list';
import { AreaGive, GiveSummary, groupWarnings, type AreaJob } from './AreaGive';

/** 0.42.0 (§4): the jobs inside a drawn area, all ticked, given to one person or one crew in one bulk change. */
vi.mock('@/auth/AuthContext', async (orig) => ({ ...(await orig<typeof import('@/auth/AuthContext')>()), useAuth: () => ({ can: () => true, me: null }) }));
vi.mock('./mapData', async (orig) => ({
  ...(await orig<typeof import('./mapData')>()),
  useJobDetails: () => new Map([['w1', { id: 'w1', number: 'WO-1', title: 'Pump leaks', assetNumber: 'P-01', assignees: ['Karim Fathy'], dueDate: '2026-12-08' }]]),
}));

const job = (i: number): AreaJob => ({ id: `w${i}`, number: `WO-${i}`, dueDate: null, assigned: false, overdue: false });
const filters = { siteId: null, due: 'all' as const, type: [], priority: [], tradeId: null, teamId: null, employeeId: null, unassigned: false };

describe('area give', () => {
  it('lists the jobs, all ticked, with title, asset, due and people', () => {
    const html = withoutStyles(renderHtml(<AreaGive jobs={[job(1), job(2)]} siteId={null} filters={filters} onGiven={() => {}} onClose={() => {}} />));
    expect(html).toContain('WO-1');
    expect(html).toContain('Pump leaks');
    expect(html).toContain('P-01');
    expect(html).toContain('Karim Fathy');
    expect(html).toContain('WO-2');
    expect((html.match(/type="checkbox"[^>]*checked=""/g) ?? []).length + (html.match(/checked=""[^>]*type="checkbox"/g) ?? []).length).toBe(2);
    expect(html).toContain('Give to a person');
    expect(html).toContain('Give to a crew');
    expect(html).not.toContain('Select at most 500 jobs');
  });

  it('refuses over 500 jobs: the limit text and the give buttons disabled', () => {
    const jobs = Array.from({ length: 501 }, (_, i) => job(i));
    const html = withoutStyles(renderHtml(<AreaGive jobs={jobs} siteId={null} filters={filters} onGiven={() => {}} onClose={() => {}} />));
    expect(html).toContain('Select at most 500 jobs. Zoom in or narrow the filter.');
    const give = html.match(/<button[^>]*>(?:(?!<\/button>)[\s\S])*Give to a person/);
    expect(give?.[0]).toContain('disabled');
  });

  it('says how many jobs went to whom, then the skipped and the warning lines', () => {
    const result: BulkResult = {
      updated: 2,
      skipped: [{ id: 'w3', number: 'WO-3', reason: 'Choose an active team of this site.' }],
      held: [],
      warnings: [{ id: 'w1', number: 'WO-1', reason: 'Added 1 of 2 team members. Left off: Karim Fathy (Electrical licence: none recorded).' }],
    };
    const html = renderHtml(<GiveSummary result={result} name="Crew A" />);
    expect(html).toContain('Gave 2 jobs to Crew A.');
    expect(html).toContain('WO-3: Choose an active team of this site.');
    expect(html).toContain('WO-1: Added 1 of 2 team members. Left off: Karim Fathy (Electrical licence: none recorded).');
  });

  it('lists a job with several warnings once, its warnings together (Task 9)', () => {
    const warnings = [
      { id: 'w1', number: 'WO-1', reason: 'Added 1 of 2 team members. Left off: Karim Fathy.' },
      { id: 'w2', number: 'WO-2', reason: 'No team member works at this site.' },
      { id: 'w1', number: 'WO-1', reason: 'Mona Adel lacks Confined space.' },
    ];
    expect(groupWarnings(warnings)).toEqual([
      { id: 'w1', number: 'WO-1', reason: 'Added 1 of 2 team members. Left off: Karim Fathy. Mona Adel lacks Confined space.' },
      { id: 'w2', number: 'WO-2', reason: 'No team member works at this site.' },
    ]);
    const html = renderHtml(<GiveSummary result={{ updated: 2, skipped: [], warnings }} name="Crew A" />);
    expect(html.match(/WO-1:/g)).toHaveLength(1);
  });

  it('has the result in Arabic', async () => {
    await i18n.changeLanguage('ar');
    try {
      expect(renderHtml(<GiveSummary result={{ updated: 2, skipped: [] }} name="طاقم أ" />)).toContain('أُسند عملان إلى طاقم أ.');
      expect(renderHtml(<GiveSummary result={{ updated: 12, skipped: [] }} name="طاقم أ" />)).toContain('أُسند 12 عملاً إلى طاقم أ.');
    } finally { await i18n.changeLanguage('en'); }
  });

  // Final review F5: the counted texts read right for every count, in both languages (CLDR forms in Arabic; the word table's sentence is "many").
  describe('counts', () => {
    const en = i18n.getFixedT('en');
    const ar = i18n.getFixedT('ar');
    const at = (n: number) => ({ count: n, n: String(n), name: 'Crew A' });
    it('gives jobs to a crew', () => {
      expect([0, 1, 2, 3, 11, 100].map((n) => en('map.gave', at(n)))).toEqual([
        'Gave 0 jobs to Crew A.', 'Gave 1 job to Crew A.', 'Gave 2 jobs to Crew A.', 'Gave 3 jobs to Crew A.', 'Gave 11 jobs to Crew A.', 'Gave 100 jobs to Crew A.',
      ]);
      expect([0, 1, 2, 3, 11, 100].map((n) => ar('map.gave', at(n)))).toEqual([
        'لم يُسند أي عمل إلى Crew A.', 'أُسند عمل واحد إلى Crew A.', 'أُسند عملان إلى Crew A.', 'أُسند 3 أعمال إلى Crew A.', 'أُسند 11 عملاً إلى Crew A.',
        'أُسند 100 عمل إلى Crew A.',
      ]);
    });
    it('counts the jobs in the area', () => {
      expect([0, 1, 2, 3, 11, 100].map((n) => en('map.inArea', at(n)))).toEqual([
        '0 jobs in the area', '1 job in the area', '2 jobs in the area', '3 jobs in the area', '11 jobs in the area', '100 jobs in the area',
      ]);
      expect([0, 1, 2, 3, 11, 100].map((n) => ar('map.inArea', at(n)))).toEqual([
        'لا توجد أعمال في المنطقة', 'عمل واحد في المنطقة', 'عملان في المنطقة', '3 أعمال في المنطقة', '11 عملاً في المنطقة', '100 عمل في المنطقة',
      ]);
    });
    it('counts the assets of a square', () => {
      expect([0, 1, 2, 3, 11, 100].map((n) => en('map.squareCount', at(n)))).toEqual([
        '0 assets without a point of their own', '1 asset without a point of its own', '2 assets without a point of their own',
        '3 assets without a point of their own', '11 assets without a point of their own', '100 assets without a point of their own',
      ]);
      expect([0, 1, 2, 3, 11, 100].map((n) => ar('map.squareCount', at(n)))).toEqual([
        'لا توجد أصول بلا نقطة خاصة بها', 'أصل واحد بلا نقطة خاصة به', 'أصلان بلا نقطة خاصة بهما', '3 أصول بلا نقطة خاصة بها',
        '11 أصلاً بلا نقطة خاصة بها', '100 أصل بلا نقطة خاصة بها',
      ]);
    });
    it('shows the count in the area panel and the summary with the forms', () => {
      const one = withoutStyles(renderHtml(<AreaGive jobs={[job(0)]} siteId={null} filters={filters} onGiven={() => {}} onClose={() => {}} />));
      expect(one).toContain('1 job in the area');
      expect(renderHtml(<GiveSummary result={{ updated: 1, skipped: [] }} name="Crew A" />)).toContain('Gave 1 job to Crew A.');
    });
  });

  it('has the 500 limit in Arabic as the word table has it', async () => {
    await i18n.changeLanguage('ar');
    try {
      const jobs = Array.from({ length: 501 }, (_, i) => job(i));
      const html = withoutStyles(renderHtml(<AreaGive jobs={jobs} siteId={null} filters={filters} onGiven={() => {}} onClose={() => {}} />));
      expect(html).toContain('اختر 500 عملاً على الأكثر. قرّب الخريطة أو ضيّق التصفية.');
    } finally { await i18n.changeLanguage('en'); }
  });
});
