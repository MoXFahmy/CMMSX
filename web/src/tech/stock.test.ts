import { describe, expect, it } from 'vitest';
import { available, canCancelRequest, canUseByQuantity, canUseStock, findPart, queuedCount, requestStores, searchParts, shortBy, stillReserved } from './stock';
import type { StockPart, TechStock } from './types';
import type { QueuedChange } from './outbox';

const part = (over: Partial<StockPart> = {}): StockPart => ({
  id: 'p1', partNumber: 'BRG-1', name: 'Bearing 6204', unitOfMeasure: 'EA', barcode: '590123', isShelfItem: false, allowNegativeStock: false,
  levels: [{ storeId: 's1', onHand: 5, reserved: 3, bin: 'A1' }], ...over,
});
const stock = (parts: StockPart[]): TechStock => ({ stores: [], parts, cancelReasons: [], pmTasks: [], counts: [], purchaseOrders: null });
const q = (seq: number, at: string, payload: unknown): QueuedChange => ({ clientId: String(seq), userId: 'u', seq, at, type: 'count.line', payload, state: 'waiting', tries: 0 });

describe('phone stock', () => {
  it('counts what the store can give a job', () => {
    expect(available(part(), 's1')).toBe(2);
    expect(available(part(), 's1', 2)).toBe(4); // this job's own reservation is its to use
    expect(available(part(), 's2')).toBe(0);
    expect(available(part({ levels: [{ storeId: 's1', onHand: 1, reserved: 4 }] }), 's1')).toBe(0);
  });

  it('says how much the store is short', () => {
    expect(shortBy(part(), 's1', 2)).toBe(0);
    expect(shortBy(part(), 's1', 5)).toBe(3);
    expect(shortBy(part({ allowNegativeStock: true }), 's1', 9)).toBe(0);
  });

  it('finds parts by number, barcode or words', () => {
    const s = stock([part(), part({ id: 'p2', partNumber: 'FLT-9', name: 'Air filter', barcode: null })]);
    expect(findPart(s, 'brg-1')?.id).toBe('p1');
    expect(findPart(s, '590123')?.id).toBe('p1');
    expect(findPart(s, 'nothing')).toBeUndefined();
    expect(searchParts(s, 'filter').map((p) => p.id)).toEqual(['p2']);
    expect(searchParts(s, 'flt').map((p) => p.id)).toEqual(['p2']);
  });

  it("finds parts by the other language's name too (0.28.0-4)", () => {
    const s = stock([part({ name: 'رولمان 6204', otherName: 'Bearing 6204' }), part({ id: 'p2', partNumber: 'FLT-9', name: 'Air filter', otherName: null, barcode: null })]);
    expect(searchParts(s, 'bearing').map((p) => p.id)).toEqual(['p1']);
    expect(searchParts(s, 'رولمان').map((p) => p.id)).toEqual(['p1']);
    expect(searchParts(s, 'air').map((p) => p.id)).toEqual(['p2']);
    expect(searchParts(stock([part()]), 'bearing').map((p) => p.id)).toEqual(['p1']); // a stored copy without otherName still works
  });

  it('works out what a planned line still reserves', () => {
    expect(stillReserved({ id: 'l', partId: 'p1', storeId: 's1', quantity: 3, issued: 1 })).toBe(2);
    expect(stillReserved({ id: 'l', partId: 'p1', storeId: 's1', quantity: 3, issued: 5 })).toBe(0);
  });

  it('takes the latest queued count of a part', () => {
    const queue = [q(1, '2026-11-22T10:00:00Z', { countId: 'c', partId: 'p1', quantity: 4 }), q(2, '2026-11-22T09:00:00Z', { countId: 'c', partId: 'p1', quantity: 9 }),
      q(3, '2026-11-22T11:00:00Z', { countId: 'other', partId: 'p1', quantity: 1 })];
    expect(queuedCount(queue, 'c', 'p1')).toBe(4);
    expect(queuedCount(queue, 'c', 'p2')).toBeUndefined();
  });
});

describe('serial parts on the phone (0.24.0)', () => {
  it("serial parts can't be used by quantity", () => {
    expect(canUseByQuantity(part())).toBe(true);
    expect(canUseByQuantity(part({ isSerialTracked: true }))).toBe(false);
  });

  it('counts and issuing follow the stock permission, and stay on for servers that send no flag', () => {
    expect(canUseStock({ can: { issueStock: true } })).toBe(true);
    expect(canUseStock({ can: { issueStock: false } })).toBe(false);
    expect(canUseStock({ can: {} })).toBe(true);
    expect(canUseStock(undefined)).toBe(true);
  });
});

describe('part requests (0.34.0)', () => {
  const withStores = { ...stock([]), stores: [{ id: 's1', code: 'A', name: 'A', siteId: 'x' }, { id: 's2', code: 'B', name: 'B', siteId: 'x' }, { id: 's3', code: 'C', name: 'C', siteId: 'y' }] };
  const job = { siteId: 'x', defaultStoreId: 's2', plannedLines: [{ id: 'l1', partId: 'p1', storeId: 's1', quantity: 1, issued: 0 }] };
  it('uses the planned line store and fixes it', () => {
    expect(requestStores(job, withStores, 'p1')).toMatchObject({ storeId: 's1', fixed: true });
    expect(requestStores(job, withStores, 'p1').options.map((s) => s.id)).toEqual(['s1']);
  });
  it('otherwise starts at the job store and offers the stores of the job site', () => {
    const r = requestStores(job, withStores, 'p9');
    expect(r).toMatchObject({ storeId: 's2', fixed: false });
    expect(r.options.map((s) => s.id)).toEqual(['s1', 's2']);
    expect(requestStores({ ...job, defaultStoreId: null }, withStores, 'p9').storeId).toBe('s1');
  });
  it('cancels only my requests, known to the server, not yet used', () => {
    expect(canCancelRequest({ id: 'r1', mine: true, state: 'requested' })).toBe(true);
    expect(canCancelRequest({ id: 'r1', mine: true, state: 'ready' })).toBe(true);
    expect(canCancelRequest({ id: 'r1', mine: true, state: 'used' })).toBe(false);
    expect(canCancelRequest({ id: 'r1', mine: false, state: 'requested' })).toBe(false);
    expect(canCancelRequest({ id: 'queued-c1', mine: true, state: 'requested' })).toBe(false);
  });
});
