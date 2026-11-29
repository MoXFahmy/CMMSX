import { describe, expect, it } from 'vitest';
import type { Dashboard } from '@/api/types';
import { renderHtml } from '@/test/render';
import { UrgentWork, WorkSummary } from './DashboardSections';

const data = {
  work: {
    open: 32, overdue: 17, late: 17, dueSoon: 5, responseLate: 2, completedLast30: 76, completedFrom: '2026-10-30', requestsAwaiting: 4,
    byStatus: [], byPriority: [],
    urgent: [
      { id: 'w1', number: 'WO-1', title: 'Soon', priority: 'Urgent', status: 'Open', dueDate: '2026-12-02' },
      { id: 'w2', number: 'WO-2', title: 'Chain broken', priority: 'Medium', status: 'Open', dueDate: '2026-11-26', assetNumber: 'AST-9' },
    ],
  },
} as unknown as Dashboard;

const hrefs = (html: string) => [...html.matchAll(/href="([^"]+)"/g)].map((m) => m[1].replace(/&amp;/g, '&'));

describe('manager overview', () => {
  it('shows four tiles and keeps every link the six old tiles had', () => {
    const html = renderHtml(<WorkSummary data={data} />);
    expect(html.match(/cmx-tile-link/g)).toHaveLength(4);
    expect(hrefs(html)).toEqual(expect.arrayContaining([
      '/work-orders', '/work-orders?view=overdue', '/work-orders?view=dueSoon', '/work-orders?view=responseLate',
      '/work-orders?tab=all&completedFrom=2026-10-30', '/work-requests',
    ]));
  });

  it('lists the late work first with how late it is, and every row opens its work order', () => {
    const html = renderHtml(<UrgentWork data={data} />);
    expect(html.indexOf('WO-2')).toBeLessThan(html.indexOf('WO-1'));
    expect(html).toContain('3 d late');
    expect(hrefs(html)).toEqual(expect.arrayContaining(['/work-orders/w1', '/work-orders/w2']));
  });
});
