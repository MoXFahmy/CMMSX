import { describe, expect, it } from 'vitest';
import { approvalItems } from './approvalItems';

describe('the home My approvals card counts stock level changes', () => {
  const mine = {
    requests: [{ id: 'r1', number: 'PR-1', siteName: 'Plant A', requestedByName: 'Al' }],
    orders: [{ id: 'o1', number: 'PO-1', siteName: 'Plant A', supplierName: 'Acme' }],
    stockLevelChanges: [{ id: 'c1', number: 'SLC-000007', proposedByName: 'Pat', lineCount: 12 }],
  };
  it('lists requests, orders and stock level changes, each with its page', () => {
    const items = approvalItems(mine);
    expect(items.map((i) => [i.kind, i.to, i.main])).toEqual([
      ['request', '/purchasing/requests/r1', 'PR-1'], ['order', '/purchasing/orders/o1', 'PO-1'], ['stockChange', '/inventory/stock-changes/c1', 'SLC-000007'],
    ]);
  });
  it('counts a person who can only approve stock level changes', () => {
    expect(approvalItems({ requests: [], orders: [], stockLevelChanges: mine.stockLevelChanges })).toHaveLength(1);
  });
  it('copes with an older answer without stockLevelChanges', () => {
    expect(approvalItems({ requests: mine.requests, orders: [] })).toHaveLength(1);
  });
});
