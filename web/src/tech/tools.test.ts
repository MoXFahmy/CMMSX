import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import { defaultReturnHours } from '@/lib/toolHours';
import { renderHtml } from '@/test/render';
import { TechContext } from './useTech';
import { JobUnits } from './JobUnits';
import { checkoutPayload, defaultHours, fitCandidates, isOverdue, needsHours, pickUnits, resolveZone, returnPayload, toolNotes, TOOL_NOTES_MAX } from './tools';
import type { StockUnit, TechBundle, TechJob, TechStock } from './types';

describe('the payloads the phone queues', () => {
  it('checks a unit out with only what was chosen', () => {
    expect(checkoutPayload('u1')).toEqual({ unitId: 'u1' });
    expect(checkoutPayload('u1', 'w1', '2026-12-08T21:59:00Z')).toEqual({ unitId: 'u1', workOrderId: 'w1', dueBackAt: '2026-12-08T21:59:00Z' });
    expect(Object.keys(checkoutPayload('u1'))).toEqual(['unitId']);
  });

  it('returns by the checkout id, with the hours when there are some', () => {
    expect(returnPayload({ checkoutId: 'k1', unitId: 'u1' }, 1.5)).toEqual({ checkoutId: 'k1', unitId: 'u1', hours: 1.5 });
    expect(Object.keys(returnPayload({ checkoutId: 'k1', unitId: 'u1' }))).toEqual(['checkoutId', 'unitId']);
  });

  it('returns a checkout that is still queued by its unit, with no checkout id (Review Focus 4, phone side)', () => {
    const queued = returnPayload({ checkoutId: 'queued-c7', unitId: 'u1' }, 2);
    expect(queued).toEqual({ unitId: 'u1', hours: 2 });
    expect('checkoutId' in queued).toBe(false);
    expect('checkoutId' in returnPayload({ unitId: 'u1' })).toBe(false);
  });

  it('keeps notes to the 300 characters the server keeps', () => {
    expect(TOOL_NOTES_MAX).toBe(300);
    expect(toolNotes('  ')).toBeNull();
    expect(toolNotes(' ok ')).toBe('ok');
    expect(toolNotes('x'.repeat(400))).toHaveLength(300);
    expect(checkoutPayload('u1', undefined, undefined, 'y'.repeat(400)).notes).toHaveLength(300);
    expect(returnPayload({ unitId: 'u1' }, undefined, 'y'.repeat(400)).notes).toHaveLength(300);
  });
});

describe('hours and due back', () => {
  it('asks for hours only on a job checkout', () => {
    expect(needsHours({ workOrderId: 'w1' })).toBe(true);
    expect(needsHours({ workOrderId: null })).toBe(false);
    expect(needsHours({})).toBe(false);
  });

  it('starts a return at the time out, as the server works it out (the web uses the same function)', () => {
    expect(defaultHours('2026-12-06T08:00:00Z', '2026-12-06T10:00:00Z', 'Africa/Cairo')).toBe(2);
    expect(defaultHours('2026-12-06T08:00:00Z', '2026-12-06T09:01:00Z', 'Africa/Cairo')).toBe(1.25);
    expect(defaultHours('2026-12-06T04:00:00Z', '2026-12-06T18:00:00Z', 'Africa/Cairo')).toBe(12);
    expect(defaultHours).toBe(defaultReturnHours);
  });

  it('is overdue once the due back time has passed, and never without one', () => {
    const row = { dueBackAt: '2026-12-06T20:00:00Z' };
    expect(isOverdue(row, '2026-12-06T19:59:00Z')).toBe(false);
    expect(isOverdue(row, '2026-12-06T20:01:00Z')).toBe(true);
    expect(isOverdue(row, new Date('2026-12-07T00:00:00Z'))).toBe(true);
    expect(isOverdue({ dueBackAt: null }, '2030-01-01T00:00:00Z')).toBe(false);
    expect(isOverdue({}, '2030-01-01T00:00:00Z')).toBe(false);
  });

  it('uses the organization zone when it is known, then the last one remembered, then the phone', () => {
    expect(resolveZone('Africa/Cairo', 'UTC', 'Europe/Paris')).toBe('Africa/Cairo');
    expect(resolveZone(undefined, 'Africa/Cairo', 'Europe/Paris')).toBe('Africa/Cairo');
    expect(resolveZone(null, null, 'Europe/Paris')).toBe('Europe/Paris');
    expect(resolveZone('', '', 'Europe/Paris')).toBe('Europe/Paris');
  });
});

const unit = (id: string, partId: string, storeId: string, extra: Partial<StockUnit> = {}): StockUnit => ({ id, assetNumber: `A-${id}`, serialNumber: `SN-${id}`, partId, storeId, ...extra });

describe('which units a job can check out', () => {
  const units = [unit('a', 'tester', 's1', { isTool: true }), unit('b', 'tester', 's1', { isTool: true, outTo: 'Sam' }), unit('c', 'tester', 's2', { isTool: true }),
    unit('d', 'drill', 's1', { isTool: true }), unit('e', 'pump', 's1')];

  it('lists the units of the planned part that are in the crib, leaving out those already out', () => {
    expect(pickUnits(units, 'tester', 's1').map((u) => u.id)).toEqual(['a']);
  });

  it('looks in every store when the planned line names none', () => {
    expect(pickUnits(units, 'tester', null).map((u) => u.id)).toEqual(['a', 'c']);
    expect(pickUnits(units, 'tester', undefined).map((u) => u.id)).toEqual(['a', 'c']);
  });

  it('never offers a unit that is not a tool', () => {
    expect(pickUnits(units, 'pump', 's1')).toEqual([]);
  });
});

describe('Fit a unit (F7)', () => {
  it('drops tool units and keeps ordinary spares', () => {
    const list = [unit('t', 'tester', 's1', { isTool: true }), unit('p', 'pump', 's1'), unit('q', 'pump', 's1', { isTool: false })];
    expect(fitCandidates(list).map((u) => u.id)).toEqual(['p', 'q']);
  });

  it('offers only the spare in the Fit picker of a job', () => {
    const stock = { stores: [{ id: 's1', code: 'ST1', name: 'Store', siteId: 'site' }], parts: [], units: [unit('t', 'tester', 's1', { isTool: true }), unit('p', 'pump', 's1')],
      cancelReasons: [], pmTasks: [], counts: [], purchaseOrders: null } as unknown as TechStock;
    const job = { id: 'w1', number: 'WO-1', title: 'Pump', siteId: 'site', roundAssets: [], asset: { id: 'x', assetNumber: 'X-1', name: 'Pump' } } as unknown as TechJob;
    const bundle = { jobs: [job], can: { logForOthers: false, cancel: false, createWorkOrders: false } } as unknown as TechBundle;
    const html = renderHtml(createElement(TechContext.Provider, { value: { stock, bundle, queue: [], sent: [], online: true, add: async () => {} } as never }, createElement(JobUnits, { job })));
    expect(html).toContain('data-spares="1"');
  });
});
