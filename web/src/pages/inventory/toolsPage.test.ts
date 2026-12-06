import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { canCloseCheckout, checkoutStateLabel, filterRows, makeUnitParts, returnHoursDefault, showCheckouts, stateLabel, toolActions, TOOL_STATES, toolsStateParam, type ToolRow } from './toolsPage';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');
const row = (over: Partial<ToolRow>): ToolRow => ({ unitId: 'u', partId: 'p', partNumber: 'T1', partName: 'Drill', unitNumber: 'U-1', state: 'inCrib', ...over });

describe('the tool state words (0.41.0)', () => {
  it('reads in Arabic as the server does', () => {
    expect(stateLabel('inCrib', tAr)).toBe('في المخزن');
    expect(stateLabel('out', tAr)).toBe('مصروفة');
    expect(stateLabel('overdue', tAr)).toBe('متأخرة');
    expect(stateLabel('lost', tAr)).toBe('مفقودة');
    expect(stateLabel('atRepair', tAr)).toBe('في الإصلاح');
  });
  it('reads in English', () => {
    expect(TOOL_STATES.map((s) => stateLabel(s, tEn))).toEqual(['In the crib', 'Out', 'Overdue', 'At repair', 'Lost']);
  });
});

describe('the Tools page filters', () => {
  const rows = [
    row({ unitId: '1', storeId: 's1', partId: 'a', state: 'inCrib' }),
    row({ unitId: '2', storeId: 's2', partId: 'a', state: 'out' }),
    row({ unitId: '3', storeId: 's1', partId: 'b', state: 'overdue' }),
  ];
  it('keeps all rows with no filter', () => { expect(filterRows(rows, {}).map((r) => r.unitId)).toEqual(['1', '2', '3']); });
  it('filters by store, state and part, all together', () => {
    expect(filterRows(rows, { storeId: 's1' }).map((r) => r.unitId)).toEqual(['1', '3']);
    expect(filterRows(rows, { state: 'overdue' }).map((r) => r.unitId)).toEqual(['3']);
    expect(filterRows(rows, { partId: 'a' }).map((r) => r.unitId)).toEqual(['1', '2']);
    expect(filterRows(rows, { storeId: 's1', partId: 'a' }).map((r) => r.unitId)).toEqual(['1']);
  });
  it('treats an empty or null filter as none', () => {
    expect(filterRows(rows, { storeId: null, state: '', partId: undefined })).toHaveLength(3);
  });
  it('reads the state from the address and ignores one it does not know (the bell links with state=overdue)', () => {
    expect(toolsStateParam('overdue')).toBe('overdue');
    expect(toolsStateParam('nonsense')).toBeUndefined();
    expect(toolsStateParam(null)).toBeUndefined();
  });
});

describe('the hours a return starts with', () => {
  it('is 3 h for 09:00 to 12:00 in the organization zone', () => {
    // Cairo is UTC+2 in December: 09:00 → 07:00Z, 12:00 → 10:00Z.
    expect(returnHoursDefault(row({ state: 'out', outAt: '2026-12-06T07:00:00Z' }), '2026-12-06T10:00:00Z', 'Africa/Cairo')).toBe(3);
  });
  it('is 0 for a tool with no time out', () => {
    expect(returnHoursDefault(row({ state: 'inCrib' }), '2026-12-06T10:00:00Z', 'Africa/Cairo')).toBe(0);
  });
});

describe('what a person may do with a tool row', () => {
  it('offers check out for a tool in the crib, return and lost for one that is out or overdue', () => {
    expect(toolActions(row({ state: 'inCrib' }), true)).toEqual(['checkout']);
    expect(toolActions(row({ state: 'out', checkoutId: 'c' }), true)).toEqual(['return', 'lost']);
    expect(toolActions(row({ state: 'overdue', checkoutId: 'c' }), true)).toEqual(['return', 'lost']);
  });
  it('offers nothing for a tool at repair or lost, nor to a person who cannot transact', () => {
    expect(toolActions(row({ state: 'atRepair' }), true)).toEqual([]);
    expect(toolActions(row({ state: 'lost' }), true)).toEqual([]);
    expect(toolActions(row({ state: 'inCrib' }), false)).toEqual([]);
    expect(toolActions(row({ state: 'out', checkoutId: 'c' }), false)).toEqual([]);
  });
  it('offers no return without a checkout to return', () => {
    expect(toolActions(row({ state: 'out' }), true)).toEqual([]);
  });
});

describe('tool units elsewhere (F6, F8)', () => {
  it('shows a unit\'s checkouts only for a tool unit', () => {
    expect(showCheckouts({ isTool: true })).toBe(true);
    expect(showCheckouts({ isTool: false })).toBe(false);
    expect(showCheckouts({})).toBe(false);
  });
  it('leaves tool parts out of the make-unit picker', () => {
    const parts = [{ id: 'a', isTool: true }, { id: 'b', isTool: false }, { id: 'c' }];
    expect(makeUnitParts(parts).map((p) => p.id)).toEqual(['b', 'c']);
  });
});

describe('a unit\'s checkouts', () => {
  it('reads Returned for one that came back, and the tool states otherwise', () => {
    expect(checkoutStateLabel('returned', tEn)).toBe('Returned');
    expect(checkoutStateLabel('returned', tAr)).toBe('أُعيدت');
    expect(checkoutStateLabel('overdue', tAr)).toBe('متأخرة');
    expect(checkoutStateLabel('lost', tEn)).toBe('Lost');
  });
  it('can be returned or marked lost only while open, by a person who may transact', () => {
    expect(canCloseCheckout({ state: 'out' }, true)).toBe(true);
    expect(canCloseCheckout({ state: 'overdue' }, true)).toBe(true);
    expect(canCloseCheckout({ state: 'out' }, false)).toBe(false);
    expect(canCloseCheckout({ state: 'returned' }, true)).toBe(false);
    expect(canCloseCheckout({ state: 'lost' }, true)).toBe(false);
  });
});
