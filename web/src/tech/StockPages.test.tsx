import type { ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { MantineProvider } from '@mantine/core';
import { MemoryRouter, Route, Routes } from 'react-router';
import { describe, expect, it } from 'vitest';
import { CountPage, JobParts, PartPage, StockSearchPage } from './StockPages';
import { TechContext } from './useTech';
import type { QueuedChange } from './outbox';
import type { StockPart, TechBundle, TechJob, TechStock } from './types';

const part: StockPart = {
  id: 'p1', partNumber: 'BRG-1', name: 'Bearing 6204', unitOfMeasure: 'EA', barcode: null, isShelfItem: false, allowNegativeStock: false,
  levels: [{ storeId: 's1', onHand: 5, reserved: 0, bin: 'A1' }],
};
const stock = { stores: [{ id: 's1', code: 'ST1', name: 'Store', siteId: 'x' }], parts: [part], cancelReasons: [], pmTasks: [], counts: [{ id: 'c1', name: 'November count', storeId: 's1' }], purchaseOrders: null } as unknown as TechStock;
const bundle = (issueStock?: boolean) => ({ jobs: [{ id: 'j1', number: 'WO-1', title: 'Swap bearing' } as unknown as TechJob], can: { logForOthers: false, cancel: false, createWorkOrders: false, issueStock } }) as unknown as TechBundle;

const page = (path: string, route: string, el: ReactNode, b: TechBundle) => renderToStaticMarkup(
  <MantineProvider>
    <TechContext.Provider value={{ stock, bundle: b, queue: [], online: true, add: async () => {} } as never}>
      <MemoryRouter initialEntries={[path]}><Routes><Route path={route} element={el} /></Routes></MemoryRouter>
    </TechContext.Provider>
  </MantineProvider>);

describe('phone stock actions follow the stock permission', () => {
  it('shows "Issue to a job" and the open counts to someone with the stock permission', () => {
    expect(page('/tech/parts/p1', '/tech/parts/:id', <PartPage />, bundle(true))).toContain('Issue to a job');
    expect(page('/tech/stock', '/tech/stock', <StockSearchPage />, bundle(true))).toContain('November count');
    expect(page('/tech/counts/c1', '/tech/counts/:id', <CountPage />, bundle(true))).toContain('November count');
  });

  it('hides "Issue to a job" and the counts from a role without it', () => {
    expect(page('/tech/parts/p1', '/tech/parts/:id', <PartPage />, bundle(false))).not.toContain('Issue to a job');
    expect(page('/tech/stock', '/tech/stock', <StockSearchPage />, bundle(false))).not.toContain('November count');
    expect(page('/tech/counts/c1', '/tech/counts/:id', <CountPage />, bundle(false))).not.toContain('Saved counts');
    expect(page('/tech/counts/c1', '/tech/counts/:id', <CountPage />, bundle(false))).not.toContain('November count');
  });

  it('keeps showing them when the server is older and sends no flag', () => {
    expect(page('/tech/parts/p1', '/tech/parts/:id', <PartPage />, bundle(undefined))).toContain('Issue to a job');
  });
});

/** A page with its own stock and queue (the first helper above fixes both). */
const pageWith = (path: string, route: string, el: ReactNode, value: Record<string, unknown>) => renderToStaticMarkup(
  <MantineProvider>
    <TechContext.Provider value={{ bundle: bundle(true), queue: [], sent: [], online: true, add: async () => {}, ...value } as never}>
      <MemoryRouter initialEntries={[path]}><Routes><Route path={route} element={el} /></Routes></MemoryRouter>
    </TechContext.Provider>
  </MantineProvider>);

describe('cycle counts on the phone (0.34.0)', () => {
  const two: StockPart = { ...part, id: 'p2', partNumber: 'SEAL-2', name: 'Seal', levels: [{ storeId: 's1', onHand: 3, reserved: 0, bin: 'B7' }] };
  const three: StockPart = { ...part, id: 'p3', partNumber: 'BELT-3', name: 'Belt', levels: [{ storeId: 's1', onHand: 1, reserved: 0, bin: null }] };
  const cycle = { ...stock, parts: [part, two, three], counts: [{ id: 'c1', name: 'ST1 cycle', storeId: 's1', kind: 'Cycle', items: ['p2', 'p1'] }] } as unknown as TechStock;
  const line = (partId: string): QueuedChange => ({ clientId: `q-${partId}`, userId: 'u', seq: 1, at: '2026-12-04T08:00:00Z', type: 'count.line', payload: { countId: 'c1', partId, quantity: 4 }, state: 'waiting', tries: 0 });

  it('cycle count page lists parts in bin order with ticks', () => {
    const html = pageWith('/tech/counts/c1', '/tech/counts/:id', <CountPage />, { stock: cycle, queue: [line('p1')] });
    // The list is the server's order (p2 before p1); the part not on the list is not shown there.
    expect(html.indexOf('SEAL-2')).toBeGreaterThan(-1);
    expect(html.indexOf('SEAL-2')).toBeLessThan(html.indexOf('BRG-1'));
    expect(html).not.toContain('BELT-3');
    expect(html).toContain('B7');
    expect(html).toContain('A1');
    expect(html).toMatch(/data-counted="true"[^>]*>(?:(?!data-counted)[\s\S])*BRG-1/);
    expect(html).toMatch(/data-counted="false"[^>]*>(?:(?!data-counted)[\s\S])*SEAL-2/);
  });

  it('ticks a part whose line was already sent, and shows no list on a full count', () => {
    const sentLine = { ...line('p2'), sentAt: 1 };
    const html = pageWith('/tech/counts/c1', '/tech/counts/:id', <CountPage />, { stock: cycle, sent: [sentLine] });
    expect(html).toMatch(/data-counted="true"[^>]*>(?:(?!data-counted)[\s\S])*SEAL-2/);
    const full = { ...cycle, counts: [{ id: 'c1', name: 'ST1 full', storeId: 's1', kind: 'Full', items: [] }] } as unknown as TechStock;
    expect(pageWith('/tech/counts/c1', '/tech/counts/:id', <CountPage />, { stock: full })).not.toContain('data-counted');
  });
});

describe('part requests on a job (0.34.0)', () => {
  const req = (id: string, state: 'requested' | 'ready' | 'used', mine: boolean, quantity = 2) => ({ id, quantity, status: state === 'used' ? 'Done' : 'Open', state, mine }) as never;
  const job = { id: 'j1', number: 'WO-1', title: 'Swap bearing', siteId: 'x', defaultStoreId: 's1', plannedParts: [], plannedLines: [{ id: 'l1', partId: 'p1', storeId: 's1', quantity: 9, issued: 0, requests: [
    req('r1', 'requested', true), req('r2', 'ready', true), req('r3', 'used', true), req('r4', 'requested', false), req('queued-c9', 'requested', true)] }] } as unknown as TechJob;
  const html = pageWith('/tech/jobs/j1', '/tech/jobs/:id', <JobParts job={job} />, { stock });

  it('shows each request as Requested, Ready or Used, and a Request parts button', () => {
    expect(html).toContain('Request parts');
    expect(html).toContain('Requested');
    expect(html).toContain('Ready');
    expect(html).toContain('Used');
  });

  it('offers Cancel only on my requests the server knows that are not used yet', () => {
    const cancels = (html.match(/data-cancel-request="([^"]+)"/g) ?? []).map((m) => m.split('"')[1]);
    expect(cancels).toEqual(['r1', 'r2']);
  });
});

describe('tool units on the phone (0.41.0)', () => {
  const tester: StockPart = { ...part, id: 'p9', partNumber: 'IT-TESTER', name: 'Insulation tester', isSerialTracked: true, levels: [] };
  const withUnits = { ...stock, parts: [part, tester], units: [
    { id: 'u1', assetNumber: 'IT-1', serialNumber: 'SN-1', partId: 'p9', storeId: 's1', isTool: true },
    { id: 'u2', assetNumber: 'IT-2', serialNumber: 'SN-2', partId: 'p9', storeId: 's1', isTool: true, outTo: 'Ali Hassan' }] } as unknown as TechStock;

  it('shows each tool unit of the part as in the crib or out to someone', () => {
    const html = pageWith('/tech/parts/p9', '/tech/parts/:id', <PartPage />, { stock: withUnits, queue: [], sent: [] });
    expect(html).toContain('SN-1');
    expect(html).toContain('In the crib');
    expect(html).toContain('Out to Ali Hassan');
    // A tool is checked out from a job, never fitted.
    expect(html).not.toContain('Serial part: fit a unit');
  });

  it('shows a unit I have queued a checkout of as out to me before it syncs', () => {
    const queued: QueuedChange = { clientId: 'c1', userId: 'u', seq: 1, at: '2026-12-06T08:00:00Z', type: 'tool.checkout', workOrderId: 'j1', payload: { unitId: 'u1', workOrderId: 'j1' }, state: 'waiting', tries: 0 };
    const html = pageWith('/tech/parts/p9', '/tech/parts/:id', <PartPage />, { stock: withUnits, queue: [queued], sent: [], fullName: 'Sam Nour' });
    expect(html).toContain('Out to Sam Nour');
  });

  it('still says to fit a unit for a serial part that is not a tool', () => {
    const plain = { ...stock, parts: [{ ...tester, isSerialTracked: true }], units: [{ id: 'u3', assetNumber: 'P-1', serialNumber: 'SN-3', partId: 'p9', storeId: 's1' }] } as unknown as TechStock;
    expect(pageWith('/tech/parts/p9', '/tech/parts/:id', <PartPage />, { stock: plain, queue: [], sent: [] })).toContain('Serial part: fit a unit');
  });
});
