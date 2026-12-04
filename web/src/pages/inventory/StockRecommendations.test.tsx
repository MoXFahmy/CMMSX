import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { ProposeBar, RecommendationsTable, StockDetailView, SummaryCards } from './StockRecommendations';
import type { StockDetail, StockRow, StockTotals } from './stockLevels';

const row = (over: Partial<StockRow> = {}): StockRow => ({
  id: 'r1', stockLevelId: 'l1', partId: 'p1', partNumber: 'BRG-100', partName: 'Bearing 6204', storeId: 's1', storeName: 'Main store', siteId: 'x1', siteName: 'Plant A',
  kind: 'Regular', class: 'High', serviceLevel: 97.5, monthlyUse: 6, leadTimeDays: 21, leadTimeSource: 'Actual', leadTimeSamples: 5,
  current: { min: 2, reorder: 4, max: 20, reorderQuantity: 10 }, recommended: { min: 3, reorder: 6, max: 12, reorderQuantity: 6 },
  valueBefore: 1200, valueAfter: 700, stockoutsBefore: 3.2, stockoutsAfter: 0.8, excessValue: 400, onHand: 15, lastUseOn: '2026-11-20', isCriticalSpare: false, isCovered: false, ...over,
});
const totals: StockTotals = { valueBefore: 5000, valueAfter: 4000, stockoutsBefore: 9.5, stockoutsAfter: 3.5, excess: 1200, toChange: 17, byKind: {} };
const table = (rows: StockRow[]) => withoutStyles(renderHtml(<RecommendationsTable rows={rows} selected={new Set()} onToggle={() => {}} onToggleAll={() => {}} onOpen={() => {}} currency="USD" />));

describe('summary cards', () => {
  const html = withoutStyles(renderHtml(<SummaryCards totals={totals} currency="USD" />));
  it('shows value and stock-outs now and recommended', () => {
    expect(html).toContain('$5,000');
    expect(html).toContain('$4,000');
    expect(html).toContain('9.5');
    expect(html).toContain('3.5');
  });
  it('shows the excess value and how many levels would change', () => {
    expect(html).toContain('$1,200');
    expect(html).toContain('>17<');
  });
});

describe('propose buttons', () => {
  const bar = (canManage: boolean) => withoutStyles(renderHtml(<ProposeBar canManage={canManage} selected={2} onSelected={() => {}} onAll={() => {}} onRecalculate={() => {}} busy={false} />));
  it('shows them with inventory.manage', () => {
    const html = bar(true);
    expect(html).toContain('Propose selected');
    expect(html).toContain('Propose all in view');
    expect(html).toContain('Recalculate now');
  });
  it('hides them without inventory.manage', () => {
    const html = bar(false);
    expect(html).not.toContain('Propose');
    expect(html).not.toContain('Recalculate');
  });
});

describe('the table', () => {
  it('shows the levels now and recommended for a row with numbers', () => {
    const html = table([row()]);
    for (const w of ['BRG-100', 'Bearing 6204', 'Main store', '$1,200', '$700']) expect(html).toContain(w);
    expect(html).toContain('3 / 6 / 12 / 6');
    expect(html).toContain('2 / 4 / 20 / 10');
  });
  it('says too soon for a new level and a level without enough history, with no numbers', () => {
    for (const kind of ['New', 'NotEnoughHistory'] as const) {
      const html = table([row({ kind, recommended: null, valueAfter: 0, stockoutsBefore: null, stockoutsAfter: null })]);
      expect(html).toContain('Too soon to recommend');
      expect(html).not.toContain('3 / 6 / 12 / 6');
    }
  });
  it('lets a row with numbers be ticked and not one without', () => {
    expect(table([row()])).toContain('aria-label="Select BRG-100"');
    expect(table([row({ recommended: null, kind: 'New' })])).not.toContain('aria-label="Select BRG-100"');
  });
  it('says so when nothing matches', () => expect(table([])).toContain('No records'));
});

describe('the detail', () => {
  const detail = (over: Partial<StockDetail> = {}): StockDetail => ({
    ...row(), months: [{ month: '2026-01', use: 4 }, { month: '2026-02', use: 8 }], leadSamples: [21, 18, 24],
    why: [{ key: 'demand', values: { perMonth: '6', months: '12' } }, { key: 'leadActual', values: { days: '21', samples: '5' } }], ...over,
  });
  const view = (d: StockDetail, aiOn: boolean) => withoutStyles(renderHtml(<StockDetailView detail={d} aiOn={aiOn} explanation={null} explaining={false} onExplain={() => {}} currency="USD" />));
  it('shows the why lines and the lead-time samples', () => {
    const html = view(detail(), true);
    expect(html).toContain('Used 6 a month');
    expect(html).toContain('21');
    expect(html).toContain('18');
  });
  it('shows Explain only when AI is on', () => {
    expect(view(detail(), true)).toContain('Explain');
    expect(view(detail(), false)).not.toContain('Explain');
  });
  it('shows no Explain and no numbers for a level that is too soon', () => {
    const html = view(detail({ kind: 'New', recommended: null, why: [{ key: 'tooSoon', values: { kind: 'New' } }], months: [{ month: '2026-01', use: 0 }] }), true);
    expect(html).toContain('Too soon to recommend');
    expect(html).not.toContain('Explain');
    expect(html).not.toContain('3 / 6 / 12 / 6');
  });
  it('says there was no use instead of drawing empty bars', () => {
    expect(view(detail({ months: [{ month: '2026-01', use: 0 }] }), false)).toContain('No use in these months');
  });
  it('shows the explanation text', () => {
    const html = withoutStyles(renderHtml(<StockDetailView detail={detail()} aiOn explanation={{ text: 'Because it is used a lot.', cached: false }} explaining={false} onExplain={() => {}} currency="USD" />));
    expect(html).toContain('Because it is used a lot.');
  });
});
