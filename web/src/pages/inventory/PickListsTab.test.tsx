import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { PickListView } from './PickListsTab';
import type { PickList, PickRow } from './pickList';

const row: PickRow = {
  lineId: 'l1', workOrderId: 'w1', workOrderNumber: 'WO-1', title: 'Replace pump', partId: 'p1', partNumber: 'P-1', partName: 'Bearing', unit: 'pc', bin: 'A1', isKit: false,
  stillToIssue: 4, staged: 0, available: 4, short: 0, neededOn: '2026-12-04', late: false,
  requests: [{ requestId: 'r1', requestedBy: 'Omar Hassan', quantity: 2, neededBy: '2026-12-04' }], stagedAt: null, partsReadyAt: null,
};
const list = (over: Partial<PickList> = {}): PickList => ({ storeId: 's1', storeCode: 'MAIN', storeName: 'Main', stagingBin: 'STG-1', day: '2026-12-04', rows: [row], putBack: [], ...over });
const html = (l: PickList, byJob = false) => withoutStyles(renderHtml(
  <PickListView list={l} byJob={byJob} quantities={{}} busy={false} onQuantity={() => {}} onStage={() => {}} onUnstage={() => {}} onReady={() => {}} onReadyAll={() => {}} onPutBack={() => {}} />));

describe('PickListsTab', () => {
  it('shows the put-back section when rows exist', () => {
    const none = html(list());
    expect(none).not.toContain('To put back');
    const some = html(list({ putBack: [{ lineId: 'l9', workOrderId: 'w9', workOrderNumber: 'WO-9', partId: 'p9', partNumber: 'P-9', partName: 'Seal', unitOfMeasure: 'pc', bin: 'B2', stagingBin: 'STG-1', quantity: 3, reason: 'closed' }] }));
    expect(some).toContain('To put back');
    expect(some).toContain('P-9');
  });

  it('shows the part, the bin and the name of who asked for it', () => {
    const h = html(list());
    for (const w of ['P-1', 'Bearing', 'A1', 'Omar Hassan', 'WO-1']) expect(h).toContain(w);
  });

  it('groups by job with a Mark ready button for each job', () => {
    const h = html(list({ rows: [row, { ...row, lineId: 'l2', workOrderId: 'w2', workOrderNumber: 'WO-2', staged: 1 }] }), true);
    expect(h).toContain('WO-2');
    expect(h).toContain('Mark ready');
    expect(h).toContain('Mark all staged jobs ready');
  });

  it('shows a short line as short', () => {
    expect(html(list({ rows: [{ ...row, available: 1, short: 3 }] }))).toContain('Short');
  });
});
