import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { ChangeDetailView, ChangesList } from './StockLevelChanges';
import type { StockChange, StockChangeLine, StockChangeSummary } from './stockChanges';

const line = (result: StockChangeLine['result'], n: number): StockChangeLine => ({
  id: `l${n}`, stockLevelId: `s${n}`, partId: `p${n}`, partNumber: `PN-${n}`, partName: `Part ${n}`, storeId: 'st1', storeName: 'Main store',
  old: { min: 2, reorder: 4, max: 20, reorderQuantity: 10 }, new: { min: 3, reorder: 6, max: 12, reorderQuantity: 6 }, result, valueBefore: 1200, valueAfter: 700, stockoutsBefore: 3.2, stockoutsAfter: 0.8,
});
const change = (over: Partial<StockChange> = {}): StockChange => ({
  id: 'c1', number: 'SLC-000007', status: 'Proposed', proposedById: 'u-prop', proposedByName: 'Pat Proposer', proposedAt: '2026-12-01T08:00:00Z', decidedById: null, decidedByName: null, decidedAt: null,
  note: 'Quarter review', rejectReason: null, lineCount: 3, lines: { total: 3, rows: [line('Pending', 1), line('Pending', 2), line('Pending', 3)] }, ...over,
});
const view = (c: StockChange, perms: string[], meId = 'u-boss', over: Partial<Parameters<typeof ChangeDetailView>[0]> = {}) => withoutStyles(renderHtml(
  <ChangeDetailView change={c} meId={meId} can={(p) => perms.includes(p)} currency="USD" page={1} onPage={() => {}} busy={false} onApprove={() => {}} onReject={() => {}} onWithdraw={() => {}} {...over} />));

describe('change detail: the lines and their results', () => {
  const decided = change({
    status: 'Applied', decidedByName: 'Bo Boss', decidedAt: '2026-12-02T08:00:00Z',
    lines: { total: 3, rows: [line('Applied', 1), line('SkippedChanged', 2), line('SkippedGone', 3)] },
  });
  it('shows Applied, Skipped (changed since) and Skipped (level removed) per line', () => {
    const html = view(decided, ['inventory.view']);
    expect(html).toContain('Applied');
    expect(html).toContain('Skipped (changed since)');
    expect(html).toContain('Skipped (level removed)');
  });
  it('shows the old and the new four of a line, and its part and store', () => {
    const html = view(decided, ['inventory.view']);
    for (const w of ['PN-1', 'Part 1', 'Main store', '2 / 4 / 20 / 10', '3 / 6 / 12 / 6', '$1,200', '$700']) expect(html).toContain(w);
  });
  it('totals what became of the lines', () => {
    expect(view(decided, ['inventory.view'])).toContain('1 applied, 2 skipped');
  });
  it('shows the proposer, the note and the reject reason', () => {
    const html = view(change({ status: 'Rejected', rejectReason: 'Wait for the audit', decidedByName: 'Bo Boss', decidedAt: '2026-12-02T08:00:00Z' }), ['inventory.view']);
    for (const w of ['SLC-000007', 'Pat Proposer', 'Quarter review', 'Wait for the audit', 'Rejected']) expect(html).toContain(w);
  });
  it('says when some levels are in stores the person cannot see', () => {
    expect(view(change({ lineCount: 5 }), ['inventory.view'])).toContain('2 more levels are at sites you cannot see.');
  });
});

describe('change detail: approve, reject and withdraw', () => {
  it('shows approve and reject to an approver who did not propose it, and no withdraw', () => {
    const html = view(change(), ['inventory.approveLevels'], 'u-boss');
    expect(html).toContain('>Approve<');
    expect(html).toContain('>Reject<');
    expect(html).not.toContain('Withdraw');
  });
  it('hides approve and reject from the proposer, who can withdraw', () => {
    const html = view(change(), ['inventory.approveLevels', 'inventory.manage'], 'u-prop');
    expect(html).not.toContain('>Approve<');
    expect(html).not.toContain('>Reject<');
    expect(html).toContain('Withdraw');
  });
  it('hides approve and reject from a person without inventory.approveLevels', () => {
    const html = view(change(), ['inventory.view', 'inventory.manage'], 'u-boss');
    expect(html).not.toContain('>Approve<');
    expect(html).not.toContain('>Reject<');
    expect(html).not.toContain('Withdraw');
  });
  it('shows no action once the change is decided', () => {
    const html = view(change({ status: 'Applied' }), ['inventory.approveLevels', 'inventory.manage'], 'u-boss');
    expect(html).not.toContain('>Approve<');
    expect(html).not.toContain('Withdraw');
  });
});

describe('the changes list', () => {
  const summary = (over: Partial<StockChangeSummary> = {}): StockChangeSummary => ({
    id: 'c1', number: 'SLC-000007', status: 'Proposed', proposedById: 'u1', proposedByName: 'Pat Proposer', proposedAt: '2026-12-01T08:00:00Z', decidedById: null, decidedByName: null,
    decidedAt: null, note: null, rejectReason: null, lineCount: 12, ...over,
  });
  it('shows the number, proposer, status and line count', () => {
    const html = withoutStyles(renderHtml(<ChangesList rows={[summary(), summary({ id: 'c2', number: 'SLC-000008', status: 'Withdrawn' })]} />));
    for (const w of ['SLC-000007', 'SLC-000008', 'Pat Proposer', 'Proposed', 'Withdrawn', '>12<']) expect(html).toContain(w);
    expect(html).toContain('/inventory/stock-changes/c1');
  });
  it('says when there are none', () => {
    expect(withoutStyles(renderHtml(<ChangesList rows={[]} />))).toContain('No records found');
  });
});
