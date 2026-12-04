import { describe, expect, it } from 'vitest';
import { changeActions, hiddenLines, resultCounts, type StockChangeLine } from './stockChanges';

const only = (...perms: string[]) => (p: string) => perms.includes(p);
const change = (over: Partial<{ status: 'Proposed' | 'Applied' | 'Rejected' | 'Withdrawn'; proposedById: string }> = {}) => ({ status: 'Proposed' as const, proposedById: 'u-prop', ...over });

describe('what a person may do with a change', () => {
  it('lets an approver other than the proposer approve and reject, not withdraw', () => {
    expect(changeActions(change(), 'u-boss', only('inventory.approveLevels'))).toEqual({ approve: true, reject: true, withdraw: false });
  });
  it('hides approve and reject from the proposer, even with the approve permission', () => {
    expect(changeActions(change(), 'u-prop', only('inventory.approveLevels', 'inventory.manage'))).toEqual({ approve: false, reject: false, withdraw: true });
  });
  it('hides approve and reject from a person without inventory.approveLevels', () => {
    expect(changeActions(change(), 'u-boss', only('inventory.manage', 'inventory.view'))).toEqual({ approve: false, reject: false, withdraw: false });
  });
  it('shows withdraw only to the proposer', () => {
    expect(changeActions(change(), 'u-prop', only('inventory.manage')).withdraw).toBe(true);
    expect(changeActions(change(), 'u-other', only('inventory.manage')).withdraw).toBe(false);
  });
  it('offers nothing once the change is decided or withdrawn', () => {
    for (const status of ['Applied', 'Rejected', 'Withdrawn'] as const)
      expect(changeActions(change({ status }), 'u-boss', only('inventory.approveLevels', 'inventory.manage'))).toEqual({ approve: false, reject: false, withdraw: false });
    expect(changeActions(change({ status: 'Applied' }), 'u-prop', only('inventory.manage')).withdraw).toBe(false);
  });
  it('offers nothing before the person is known', () => {
    expect(changeActions(change(), undefined, only('inventory.approveLevels', 'inventory.manage')).withdraw).toBe(false);
  });
});

describe('line results', () => {
  const line = (result: StockChangeLine['result']) => ({ result }) as StockChangeLine;
  it('counts each result', () => {
    expect(resultCounts([line('Applied'), line('Applied'), line('SkippedChanged'), line('SkippedGone'), line('Pending')]))
      .toEqual({ Pending: 1, Applied: 2, SkippedChanged: 1, SkippedGone: 1 });
  });
  it('counts the lines in stores the reader cannot see', () => {
    expect(hiddenLines({ lineCount: 10, lines: { total: 7 } })).toBe(3);
    expect(hiddenLines({ lineCount: 7, lines: { total: 7 } })).toBe(0);
  });
});
