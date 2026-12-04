import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { SlowTable, txFor } from './SlowStock';
import type { SlowRow } from './stockLevels';

const row = (over: Partial<SlowRow> = {}): SlowRow => ({
  id: 'r1', stockLevelId: 'l1', partId: 'p1', partNumber: 'BRG-100', partName: 'Bearing 6204', storeId: 's1', storeName: 'Main store', siteId: 'x1', siteName: 'Plant A', kind: 'Obsolete',
  onHand: 14, value: 560, lastUseOn: '2025-02-01', usedIn: [{ storeId: 's2', storeName: 'Line store', siteName: 'Plant B' }, { storeId: 's3', storeName: 'Spares', siteName: 'Plant A' }], ...over,
});
const table = (rows: SlowRow[], canTransact: boolean, selected = new Set<string>()) => withoutStyles(renderHtml(
  <SlowTable rows={rows} selected={selected} onToggle={() => {}} onToggleAll={() => {}} canTransact={canTransact} canManage onMove={() => {}} onWriteOff={() => {}} currency="USD" />));

describe('the slow list', () => {
  it('shows the part, store, kind, on hand, value at risk, last use and where it is used', () => {
    const html = table([row()], true);
    for (const w of ['BRG-100', 'Bearing 6204', 'Main store', 'Obsolete', '>14<', '$560', 'Line store', 'Plant B']) expect(html).toContain(w);
  });
  it('shows Move and Write off with inventory.transact', () => {
    const html = table([row()], true);
    expect(html).toContain('Move');
    expect(html).toContain('Write off');
  });
  it('hides Move and Write off without inventory.transact', () => {
    const html = table([row()], false);
    expect(html).not.toContain('Move');
    expect(html).not.toContain('Write off');
  });
  it('lets a row be ticked', () => {
    expect(table([row()], true)).toContain('aria-label="Select BRG-100"');
  });
  it('says when nothing is slow', () => {
    expect(table([], true)).toContain('No records found');
  });
});

describe('Move and Write off open the existing dialogs, prefilled', () => {
  it('Move opens a transfer from the row\'s store to the first store where the part is used', () => {
    expect(txFor(row(), 'move')).toEqual({
      kind: 'transfer', defaults: { partId: 'p1', part: { id: 'p1', partNumber: 'BRG-100', name: 'Bearing 6204' }, storeId: 's1', toStoreId: 's2', quantity: 14 },
    });
  });
  it('Move leaves the destination open when the part is used nowhere else', () => {
    expect(txFor(row({ usedIn: [] }), 'move').defaults.toStoreId).toBeNull();
  });
  it('Write off opens an adjustment of the row\'s on hand', () => {
    expect(txFor(row(), 'writeOff')).toEqual({
      kind: 'adjust', defaults: { partId: 'p1', part: { id: 'p1', partNumber: 'BRG-100', name: 'Bearing 6204' }, storeId: 's1', quantity: 14 },
    });
  });
});
