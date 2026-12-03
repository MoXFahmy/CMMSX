import { describe, expect, it } from 'vitest';
import '@/i18n';
import type { CodeCheck, WorkOrderDetail } from '@/api/types';
import { renderHtml, withoutStyles } from '@/test/render';
import { CodeCheckCell, CodeCheckPanel } from './CodeCheckPanel';

const flagged: CodeCheck = { status: 'Flagged', reasons: ['Missing', 'CatchAll'], source: 'Completion', flaggedAt: '2026-11-30T10:00:00Z' };
const wo = (over: Partial<WorkOrderDetail> = {}) => ({
  id: 'w1', number: 'WO-7', status: 'Completed', codeCheck: flagged,
  symptomId: 's1', symptom: { id: 's1', code: 'LEAK', name: 'Leaking' }, failureCodeId: 'c1', failureCode: { id: 'c1', code: 'OTH', name: 'Other' },
  remedyId: null, remedy: null, ...over,
}) as unknown as WorkOrderDetail;
const panel = (w: WorkOrderDetail, canReview: boolean) => withoutStyles(renderHtml(<CodeCheckPanel w={w} canReview={canReview} onCorrect={() => {}} onDone={async () => {}} />));

describe('codes to check on the work order (0.31.0)', () => {
  it('CodeCheckPanel lists reasons and hides buttons without close permission', () => {
    const html = panel(wo(), false);
    expect(html).toContain('Codes to check');
    expect(html).toContain('A breakdown without a cause, or a symptom without a remedy');
    expect(html).toContain('A catch-all code was used');
    expect(html).not.toContain('This combination has never been recorded on this kind of asset');
    // The codes as recorded.
    expect(html).toContain('LEAK · Leaking');
    expect(html).toContain('OTH · Other');
    expect(html).not.toContain('Codes are right');
    expect(html).not.toContain('Correct the codes');

    const reviewer = panel(wo(), true);
    expect(reviewer).toContain('Codes are right');
    expect(reviewer).toContain('Correct the codes');
  });

  it('shows every reason in words', () => {
    const html = panel(wo({ codeCheck: { ...flagged, reasons: ['Missing', 'UnusualPair', 'PassedOver', 'CatchAll'] } }), true);
    for (const line of ['A breakdown without a cause, or a symptom without a remedy', 'This combination has never been recorded on this kind of asset',
      'A strong suggestion was passed over', 'A catch-all code was used']) expect(html).toContain(line);
    expect(html).not.toContain('Codes without notes'); // dropped in the 3 Dec tuning
  });

  it('shows only on finished work that is still flagged', () => {
    expect(panel(wo({ status: 'Closed' }), true)).toContain('Codes to check');
    expect(panel(wo({ status: 'InProgress' }), true)).toBe('');
    expect(panel(wo({ codeCheck: { ...flagged, status: 'Confirmed' } }), true)).toBe('');
    expect(panel(wo({ codeCheck: null }), true)).toBe('');
  });
});

describe('the list\'s code check column (0.31.0)', () => {
  it('tags a flagged row with its reasons', () => {
    const html = renderHtml(<CodeCheckCell status="Flagged" reasons={['Missing', 'PassedOver']} />);
    expect(html).toContain('Flagged');
    expect(html).toContain('Missing code');
    expect(html).toContain('Passed over');
    expect(html).not.toContain('No notes');
    expect(html).not.toContain('Was flagged');
  });

  it('shows a reviewed row\'s reasons as past, not as current problems', () => {
    const html = renderHtml(<CodeCheckCell status="Changed" reasons={['Missing', 'CatchAll']} />);
    expect(html).toContain('Corrected');
    expect(html).toContain('Was flagged: Missing code, Catch-all');
    expect(renderHtml(<CodeCheckCell status="Confirmed" reasons={['UnusualPair']} />)).toContain('Was flagged: Unusual pair');
    // A supervisor's own correction of unflagged work has no reasons to show.
    expect(renderHtml(<CodeCheckCell status="Changed" reasons={[]} />)).not.toContain('Was flagged');
  });

  it('is empty without a check', () => {
    expect(withoutStyles(renderHtml(<CodeCheckCell status={null} reasons={null} />))).toBe('—');
  });
});
