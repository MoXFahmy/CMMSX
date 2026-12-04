import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { STOCK_SUBTABS, subtabOf } from './StockLevelsTab';
import { fmtPrice } from '@/components/utils';
import { LIST_PAGE_SIZE, activeFilters, cardFigures, changeLabel, filterOf, filterQuery, kindLabel, monthBars, whyLines, type StockFour, type StockTotals } from './stockLevels';

const t = (k: string, o?: Record<string, unknown>) => i18n.t(k, o) as string;
const four = (min: number, reorder: number, max: number, reorderQuantity: number): StockFour => ({ min, reorder, max, reorderQuantity });

describe('changeLabel', () => {
  it('says up when the recommended levels are higher', () => expect(changeLabel(four(2, 4, 10, 6), four(3, 6, 14, 8))).toBe('up'));
  it('says down when they are lower', () => expect(changeLabel(four(2, 4, 10, 6), four(1, 2, 6, 4))).toBe('down'));
  it('says same when the four are equal', () => expect(changeLabel(four(2, 4, 10, 6), four(2, 4, 10, 6))).toBe('same'));
  it('says stop when the recommendation is to stop re-ordering a level that has numbers', () => expect(changeLabel(four(2, 4, 10, 6), four(0, 0, 0, 0))).toBe('stop'));
  it('says same for a level that already has no numbers, and for a row with no recommendation', () => {
    expect(changeLabel(four(0, 0, 0, 0), four(0, 0, 0, 0))).toBe('same');
    expect(changeLabel(four(2, 4, 10, 6), null)).toBe('same');
  });
  it('goes by the maximum first, then the re-order level', () => {
    expect(changeLabel(four(2, 4, 10, 6), four(1, 3, 12, 2))).toBe('up');
    expect(changeLabel(four(2, 4, 10, 6), four(9, 9, 10, 9))).toBe('up');
    expect(changeLabel(four(2, 4, 10, 6), four(9, 3, 10, 9))).toBe('down');
  });
});

describe('whyLines', () => {
  it('words the lead time from received orders with its number of deliveries', () => {
    const [line] = whyLines([{ key: 'leadActual', values: { days: '21', samples: '5' } }], t);
    expect(line).toContain('21');
    expect(line).toContain('5');
    expect(line).toContain('received orders');
  });
  it('words a planned lead time with where it came from', () => {
    const [line] = whyLines([{ key: 'leadPlanned', values: { days: '14', source: 'Catalogue' } }], t);
    expect(line).toContain('14');
    expect(line).toContain('catalogue');
  });
  it('words the insurance line with the number kept', () => {
    const [line] = whyLines([{ key: 'insurance', values: { n: '1' } }], t);
    expect(line).toContain('at least 1');
  });
  it('words the service level with the class and why the part has it', () => {
    const [line] = whyLines([{ key: 'serviceLevel', values: { percent: '99', class: 'Critical', rule: 'asset', assets: 'AST-1, AST-2', more: '3' } }], t);
    expect(line).toContain('99%');
    expect(line).toContain('Critical');
    expect(line).toContain('AST-1, AST-2');
    expect(line).toContain('3 more');
  });
  it('has words for every why key in both languages', () => {
    const keys = ['demand', 'sporadic', 'leadActual', 'leadPlanned', 'serviceLevel', 'insurance', 'floor', 'pack', 'eoq', 'cover', 'stop', 'tooSoon'];
    for (const lng of ['en', 'ar']) for (const k of keys) expect(i18n.getFixedT(lng)(`stock.why.${k}`)).not.toBe(`stock.why.${k}`);
  });
  it('words the cost of ordering as money in the organization\'s currency', () => {
    const eoq = { key: 'eoq', values: { orderingCost: '150', holdingRate: '25' } };
    const [usd] = whyLines([eoq], t, 'USD');
    expect(usd).toContain('($150.00)');
    expect(usd).toContain('25%');
    expect(whyLines([eoq], t, 'EGP')[0]).toContain(`(${fmtPrice(150, 'EGP')})`);
  });
  it('keeps the lines in the order sent', () => {
    const lines = whyLines([{ key: 'demand', values: { perMonth: '12', months: '12' } }, { key: 'cover', values: { days: '90' } }], t);
    expect(lines).toHaveLength(2);
    expect(lines[0]).toContain('12');
    expect(lines[1]).toContain('90');
  });
});

describe('kindLabel', () => {
  it('words every kind', () => {
    for (const k of ['Regular', 'Sporadic', 'CriticalInsurance', 'New', 'NotEnoughHistory', 'SlowMoving', 'Obsolete', 'NoUse']) expect(kindLabel(k, t)).not.toContain('stock.kind');
  });
});

describe('cardFigures', () => {
  const totals: StockTotals = { valueBefore: 1000, valueAfter: 800, stockoutsBefore: 6.5, stockoutsAfter: 2.1, excess: 300, toChange: 42, byKind: {} };
  it('gives value and stock-outs now and after', () => {
    const c = cardFigures(totals);
    expect(c.value).toEqual({ now: 1000, after: 800 });
    expect(c.stockouts).toEqual({ now: 6.5, after: 2.1 });
    expect(c.excess).toBe(300);
  });
  it('takes the fourth card from how many levels would change', () => expect(cardFigures(totals).toChange).toBe(42));
});

describe('monthBars', () => {
  it('gives no bars when every month is 0', () => {
    expect(monthBars([{ month: '2026-01', use: 0 }, { month: '2026-02', use: 0 }])).toEqual([]);
    expect(monthBars([])).toEqual([]);
  });
  it('gives the months oldest first', () => {
    const bars = monthBars([{ month: '2026-02', use: 5 }, { month: '2026-01', use: 0 }]);
    expect(bars.map((b) => b.month)).toEqual(['2026-01', '2026-02']);
    expect(bars.map((b) => b.use)).toEqual([0, 5]);
  });
});

describe('the filter', () => {
  it('reads the address and ignores unknown values', () => {
    const f = filterOf(new URLSearchParams('site=s1&class=Critical&kind=Bogus&spare=1&changes=1&sort=part&search=%20pump%20'));
    expect(f).toEqual({ siteId: 's1', storeId: null, class: 'Critical', kind: null, criticalSpare: true, search: 'pump', changesOnly: true, sort: 'part' });
    expect(activeFilters(f)).toBe(5);
  });
  it('sends only what is set, with the server names', () => {
    expect(filterQuery(filterOf(new URLSearchParams('class=High')))).toEqual({ class: 'High', sort: 'excess' });
  });
});

describe('the Stock levels sub-tabs (0.38.0)', () => {
  it('lists Recommendations, Slow and obsolete, Critical spares and Changes, in that order', () => {
    expect(STOCK_SUBTABS).toEqual(['recommendations', 'slow', 'critical-spares', 'changes']);
  });
  it('takes the sub-tab named in the address, else the first', () => {
    expect(subtabOf('changes')).toBe('changes');
    expect(subtabOf('slow')).toBe('slow');
    expect(subtabOf('nonsense')).toBe('recommendations');
    expect(subtabOf(null)).toBe('recommendations');
  });
});

describe('list pages', () => {
  it('hold 100 lines, the most the server sends', () => expect(LIST_PAGE_SIZE).toBe(100));
});
