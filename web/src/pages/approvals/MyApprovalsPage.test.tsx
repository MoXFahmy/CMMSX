import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { StockChangesCard, isNothing } from './MyApprovalsPage';

const items = [
  { id: 'c1', number: 'SLC-000007', proposedByName: 'Pat Proposer', proposedAt: '2026-12-01T08:00:00Z', lineCount: 12 },
  { id: 'c2', number: 'SLC-000008', proposedByName: 'Sam Store', proposedAt: '2026-12-02T08:00:00Z', lineCount: 3 },
];

describe('My approvals: stock level changes', () => {
  it('lists each change with its proposer and line count, and the count of changes', () => {
    const html = withoutStyles(renderHtml(<StockChangesCard items={items} />));
    for (const w of ['Stock level changes', 'SLC-000007', 'SLC-000008', 'Pat Proposer', 'Sam Store', '>12<', '>3<']) expect(html).toContain(w);
    expect(html).toContain('>2<'); // the count badge
    expect(html).toContain('/inventory/stock-changes/c1');
  });
  it('shows nothing for no changes', () => {
    expect(withoutStyles(renderHtml(<StockChangesCard items={[]} />))).toBe('');
  });
  it('is not "nothing waiting" when only a stock level change waits', () => {
    expect(isNothing({ requests: [], orders: [], sentBack: [], stockLevelChanges: items })).toBe(false);
    expect(isNothing({ requests: [], orders: [], sentBack: [], stockLevelChanges: [] })).toBe(true);
    expect(isNothing({ requests: [], orders: [], sentBack: [] })).toBe(true);
  });
});
