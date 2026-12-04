import { describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';

vi.mock('@/api/client', async (orig) => ({ ...(await orig<typeof import('@/api/client')>()), get: vi.fn() }));

import { get } from '@/api/client';
import { SlowPager, SlowSummary, SlowTable, slowPage, txFor } from './SlowStock';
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

describe('the slow list is paged by the server', () => {
  it('asks for one page of 100 lines', async () => {
    vi.mocked(get).mockResolvedValueOnce({ total: 250, value: 12345.6, rows: [] });
    expect(await slowPage(2)).toEqual({ total: 250, value: 12345.6, rows: [] });
    expect(get).toHaveBeenCalledWith('/stock-optimisation/slow', { page: 2, pageSize: 100 });
  });
  it('shows the count and value at risk of the whole list, as the server sends them', () => {
    expect(withoutStyles(renderHtml(<SlowSummary total={250} value={12345.6} currency="USD" />))).toContain('250 levels, $12,345.60 of stock at risk');
  });
  it('says one level in the singular', () => {
    expect(withoutStyles(renderHtml(<SlowSummary total={1} value={40} currency="USD" />))).toContain('1 level, $40.00 of stock at risk');
  });
  it('has the Arabic forms for one, two and more', () => {
    const ar = i18n.getFixedT('ar');
    expect(ar('stock.slow.total', { count: 1, value: 'X' })).toContain('مستوى واحد');
    expect(ar('stock.slow.total', { count: 2, value: 'X' })).toContain('مستويان');
    expect(ar('stock.slow.total', { count: 5, value: 'X' })).toContain('5 مستويات');
    for (const n of [0, 1, 2, 5, 11, 100]) expect(ar('stock.slow.total', { count: n, value: 'X' })).toContain('X');
  });
  it('shows the pager past 100 lines, on the page asked for', () => {
    const html = renderHtml(<SlowPager total={250} page={2} onPage={() => {}} />);
    expect(html).toMatch(/<button[^>]*aria-current="page"[^>]*>2<\/button>/);
    expect(html).toMatch(/>3<\/button>/);
    expect(html).not.toMatch(/>4<\/button>/);
  });
  it('shows no pager for 100 lines or fewer', () => {
    expect(withoutStyles(renderHtml(<SlowPager total={100} page={1} onPage={() => {}} />))).toBe('');
  });
});
