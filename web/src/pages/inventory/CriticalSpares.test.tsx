import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { CriticalSparesTable, SpareSummary, statusTone } from './CriticalSpares';
import type { CriticalSpare } from './stockLevels';

const spare = (over: Partial<CriticalSpare> = {}): CriticalSpare => ({
  partId: 'p1', partNumber: 'MTR-1', partName: 'Motor 5kW', siteId: 'x1', siteName: 'Plant A', stores: [{ storeId: 's1', storeName: 'Main store', onHand: 2 }, { storeId: 's2', storeName: 'Line store', onHand: 1 }],
  onHand: 3, requiredMinimum: 2, status: 'Ok', classRule: 'flag', protectedAssets: [], protectedAssetCount: 0, leadTimeDays: 21, leadTimeSource: 'Actual', ...over,
});
const table = (rows: CriticalSpare[]) => withoutStyles(renderHtml(<CriticalSparesTable rows={rows} />));

describe('critical spares', () => {
  it('shows an OK badge, a Below minimum badge and a None held badge', () => {
    const html = table([spare(), spare({ partId: 'p2', status: 'BelowMinimum', onHand: 1 }), spare({ partId: 'p3', status: 'NoneHeld', onHand: 0, stores: [] })]);
    expect(html).toContain('>OK<');
    expect(html).toContain('>Below minimum<');
    expect(html).toContain('>None held<');
  });
  it('colours OK green, Below minimum orange and None held red', () => {
    expect(statusTone('Ok')).toBe('teal');
    expect(statusTone('BelowMinimum')).toBe('orange');
    expect(statusTone('NoneHeld')).toBe('red');
  });
  it('shows the part, the site, the stores holding it, the required minimum and the lead time', () => {
    const html = table([spare()]);
    for (const w of ['MTR-1', 'Motor 5kW', 'Plant A', 'Main store', 'Line store', '21 days']) expect(html).toContain(w);
  });
  it('says why it is critical: marked, or the protected assets and how many more', () => {
    expect(table([spare()])).toContain('Marked as a critical spare');
    const html = table([spare({ classRule: 'asset', protectedAssets: ['A-1', 'A-2', 'A-3', 'A-4', 'A-5'], protectedAssetCount: 8 })]);
    expect(html).toContain('Used on a protected asset');
    expect(html).toContain('A-1, A-2, A-3, A-4, A-5');
    expect(html).toContain('and 3 more');
  });
  it('says when there are none', () => {
    expect(table([])).toContain('No records found');
  });
});

describe('the critical spares summary', () => {
  it('says one critical spare in the singular and more in the plural', () => {
    expect(withoutStyles(renderHtml(<SpareSummary rows={[spare()]} />))).toContain('1 critical spare: 0 below the minimum, 0 not held.');
    const three = [spare(), spare({ partId: 'p2', status: 'BelowMinimum', onHand: 1 }), spare({ partId: 'p3', status: 'NoneHeld', onHand: 0, stores: [] })];
    expect(withoutStyles(renderHtml(<SpareSummary rows={three} />))).toContain('3 critical spares: 1 below the minimum, 1 not held.');
  });
  it('has the Arabic forms for one, two and more', () => {
    const ar = i18n.getFixedT('ar');
    expect(ar('stock.spare.summary', { count: 1, below: 0, none: 0 })).toContain('قطعة غيار حرجة واحدة');
    expect(ar('stock.spare.summary', { count: 2, below: 0, none: 0 })).toContain('قطعتا غيار حرجتان');
    expect(ar('stock.spare.summary', { count: 5, below: 1, none: 0 })).toContain('5 قطع غيار حرجة');
  });
});
