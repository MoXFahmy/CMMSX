import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml } from '@/test/render';
import { SupportVisitsSection } from './SupportVisitsSection';

const visit = { operatorName: 'Sam Operator', startedAt: '2026-12-01T10:00:00Z', endedAt: '2026-12-01T10:30:00Z', reason: 'Fix the PM schedule', changes: 3 };

describe('the access review visits section (0.30.1)', () => {
  it('lists each visit with who, why and how many changes', () => {
    const html = renderHtml(<SupportVisitsSection visits={[visit]} when={(iso) => `at ${iso}`} />);
    expect(html).toContain('CWorks support visits');
    expect(html).toContain('Sam Operator');
    expect(html).toContain('Fix the PM schedule');
    expect(html).toContain('>3<');
  });
  it('says so when there were none, and for a review signed before 0.30.1', () => {
    expect(renderHtml(<SupportVisitsSection visits={[]} when={(iso) => iso} />)).toContain('No visits in this period.');
    expect(renderHtml(<SupportVisitsSection visits={undefined} when={(iso) => iso} />)).toContain('No visits in this period.');
  });
});
