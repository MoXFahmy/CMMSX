import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { ReportKpis } from './ReportKpis';

const fmt = (v: unknown) => String(v);

describe('report figures (0.31.0)', () => {
  it('a report KPI with listQuery links to the list', () => {
    const html = renderHtml(<ReportKpis fmt={fmt} summary={[
      { label: 'Breakdowns', value: 12, type: 'number' },
      { label: 'Flagged, still to check', value: 3, type: 'number', listQuery: 'tab=all&completedFrom=2026-01-01&codeCheck=flagged' },
    ]} />);
    // The same address a report row with listQuery opens.
    expect(html).toContain('href="/work-orders?tab=all&amp;completedFrom=2026-01-01&amp;codeCheck=flagged"');
    expect(html.match(/<a /g) ?? []).toHaveLength(1);
    const plain = html.slice(0, html.indexOf('<a '));
    expect(plain).toContain('Breakdowns');
    expect(plain).toContain('12');
  });
});
