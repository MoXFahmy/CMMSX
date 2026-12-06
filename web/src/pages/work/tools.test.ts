import { describe, expect, it } from 'vitest';
import { defaultReturnHours, timeOutHours } from '@/lib/toolHours';
import { changeHoursRequest, checkoutBody, hasHolder, hoursRequired, isToolCost, MAX_TOOL_NOTES, plannedToolCost, planToolChoices, returnBody, showToolsPage, showToolsTab, toolStoreOptions, unitOptions } from './tools';

describe('planned tool cost', () => {
  it('is planned hours × quantity × the part rate, added up', () => {
    expect(plannedToolCost([{ plannedHours: 2, quantity: 1, rate: 15 }])).toBe(30);
    expect(plannedToolCost([{ plannedHours: 2, quantity: 3, rate: 15 }, { plannedHours: null, quantity: 2, rate: 40 }, { plannedHours: 0.5, quantity: 1, rate: 7.5 }])).toBe(93.75);
    expect(plannedToolCost([])).toBe(0);
  });
});

describe('a tool charge on the costs list', () => {
  it('is a cost that came from a tool checkout', () => {
    expect(isToolCost({ toolCheckoutId: 'c1' })).toBe(true);
    expect(isToolCost({ toolCheckoutId: null })).toBe(false);
    expect(isToolCost({})).toBe(false);
  });
});

describe('the hours a return starts with (the server rule)', () => {
  it('counts 22:00 to 02:00 in Cairo as 4 hours, whatever zone the browser is in', () => {
    // Cairo is UTC+2 in December: 22:00 → 20:00Z, 02:00 next day → 00:00Z.
    expect(defaultReturnHours('2026-12-06T20:00:00Z', '2026-12-07T00:00:00Z', 'Africa/Cairo')).toBe(4);
  });
  it('rounds the time out up to the next quarter hour', () => {
    expect(defaultReturnHours('2026-12-06T08:00:00Z', '2026-12-06T09:01:00Z', 'Africa/Cairo')).toBe(1.25);
    expect(timeOutHours('2026-12-06T08:00:00Z', '2026-12-06T08:15:00Z')).toBe(0.25);
    expect(timeOutHours('2026-12-06T08:00:00Z', '2026-12-06T08:15:01Z')).toBe(0.5);
  });
  it('is 0 when it came back at or before it went out', () => {
    expect(defaultReturnHours('2026-12-06T08:00:00Z', '2026-12-06T08:00:00Z', 'Africa/Cairo')).toBe(0);
    expect(defaultReturnHours('2026-12-06T09:00:00Z', '2026-12-06T08:00:00Z', 'Africa/Cairo')).toBe(0);
  });
  it('caps at 12 hours for each calendar day the checkout spans, in the organization zone', () => {
    // Out 09:00 Cairo one day, back 09:00 two days later: 3 calendar days touched, 48 h out, capped at 36.
    expect(defaultReturnHours('2026-12-06T07:00:00Z', '2026-12-08T07:00:00Z', 'Africa/Cairo')).toBe(36);
    // Same 10 h out inside one day stays 10.
    expect(defaultReturnHours('2026-12-06T06:00:00Z', '2026-12-06T16:00:00Z', 'Africa/Cairo')).toBe(10);
    // 14 h out inside one Cairo day is capped at 12.
    expect(defaultReturnHours('2026-12-06T04:00:00Z', '2026-12-06T18:00:00Z', 'Africa/Cairo')).toBe(12);
  });
  it('counts the days in the organization zone, not UTC', () => {
    // 21:30Z to 22:30Z is 23:30 to 00:30 Cairo: two calendar days, 1 h out, no cap.
    expect(defaultReturnHours('2026-12-06T21:30:00Z', '2026-12-06T22:30:00Z', 'Africa/Cairo')).toBe(1);
  });
});

describe('a bad zone', () => {
  it('does not throw: the reader\'s own zone stands in', () => {
    expect(() => defaultReturnHours('2026-12-06T08:00:00Z', '2026-12-06T09:00:00Z', 'Not/AZone')).not.toThrow();
    expect(defaultReturnHours('2026-12-06T08:00:00Z', '2026-12-06T09:00:00Z', 'Not/AZone')).toBe(1);
  });
});

describe('the bodies the tool dialogs send', () => {
  it('checks out to the job, trimming notes and leaving a blank due-back to the server', () => {
    expect(checkoutBody({ employeeId: 'e1', workOrderId: 'w1', dueBackAt: null, notes: '  ' })).toEqual({ employeeId: 'e1', workOrderId: 'w1', dueBackAt: null, notes: null });
    expect(checkoutBody({ employeeId: null, workOrderId: 'w1', dueBackAt: '2026-12-07T10:00:00Z', notes: ' back soon ' }).notes).toBe('back soon');
  });
  it('returns with the hours and notes; a blank hours box is sent as none (the server then works it out)', () => {
    expect(returnBody({ hours: 2.5, notes: ' ok ' })).toEqual({ hours: 2.5, notes: 'ok', rowVersion: undefined });
    expect(returnBody({ hours: '', notes: '' }).hours).toBeNull();
  });
  it('changes the hours of a return with the row version of that return', () => {
    expect(changeHoursRequest({ checkoutId: 'c9', rowVersion: 'AAAB' }, 1.75)).toEqual({ url: '/tools/checkouts/c9', body: { hours: 1.75, rowVersion: 'AAAB' } });
  });
  it('needs hours for a change', () => {
    expect(hoursRequired('')).toBe(true);
    expect(hoursRequired(0)).toBe(false);
  });
  it('keeps notes within what the server keeps', () => { expect(MAX_TOOL_NOTES).toBe(300); });
});

describe('the tools a job can check out', () => {
  const units = [
    { unitId: 'u1', partId: 'p', partNumber: 'T1', partName: 'Drill', unitNumber: '001', state: 'inCrib', storeCode: 'MAIN' },
    { unitId: 'u2', partId: 'p', partNumber: 'T1', partName: 'Drill', unitNumber: '002', state: 'inCrib', storeCode: 'OTHER' },
    { unitId: 'u3', partId: 'p', partNumber: 'T1', partName: 'Drill', unitNumber: '003', state: 'out', storeCode: 'MAIN' },
  ];
  it('lists crib units only, in the job\'s site stores when they are given', () => {
    expect(unitOptions(units).map((o) => o.value)).toEqual(['u1', 'u2']);
    expect(unitOptions(units, ['MAIN']).map((o) => o.value)).toEqual(['u1']);
    expect(unitOptions(units, [])).toEqual([]);
  });
});

describe('the planned-tool picker options', () => {
  const found = [{ id: 'a', partNumber: 'T1', name: 'Drill' }, { id: 'b', partNumber: 'T2', name: 'Saw' }];
  it('keeps the chosen tool when the search for its label finds nothing', () => {
    expect(planToolChoices([], { value: 'a', label: 'T1 · Drill' }, [])).toEqual([{ value: 'a', label: 'T1 · Drill' }]);
  });
  it('lists the chosen tool once, and leaves out the ones already planned', () => {
    expect(planToolChoices(found, { value: 'a', label: 'T1 · Drill' }, ['b']).map((o) => o.value)).toEqual(['a']);
    expect(planToolChoices(found, null, ['b']).map((o) => o.value)).toEqual(['a']);
  });
  it('does not drop the chosen tool because it is among the planned ones (editing that line)', () => {
    expect(planToolChoices(found, { value: 'a', label: 'T1 · Drill' }, ['a']).map((o) => o.value)).toEqual(['a', 'b']);
  });
});

describe('a checkout needs someone to hold the tool', () => {
  it('is a person, a job or both', () => {
    expect(hasHolder({ employeeId: 'e', workOrderId: null })).toBe(true);
    expect(hasHolder({ employeeId: null, workOrderId: 'w' })).toBe(true);
    expect(hasHolder({ employeeId: 'e', workOrderId: 'w' })).toBe(true);
    expect(hasHolder({ employeeId: null, workOrderId: null })).toBe(false);
  });
});

describe('the Tools tab and the Tools page show only once something is set up', () => {
  const empty = { planned: [], out: [], returned: [] };
  it('shows the tab when the server sends a tools block, even an empty one (a tool part exists)', () => {
    expect(showToolsTab({ tools: empty })).toBe(true);
  });
  it('hides the tab when the server sends no tools block (no tool part and nothing on the job)', () => {
    expect(showToolsTab({ tools: null })).toBe(false);
    expect(showToolsTab({})).toBe(false);
  });
  it('shows the Inventory Tools button only when the organization has a tool part', () => {
    expect(showToolsPage({ toolParts: true })).toBe(true);
    expect(showToolsPage({ toolParts: false })).toBe(false);
    expect(showToolsPage({})).toBe(false);
    expect(showToolsPage(null)).toBe(false);
    expect(showToolsPage(undefined)).toBe(false);
  });
});

describe('the stores a planned tool can be taken from', () => {
  const stores = [
    { id: 's1', code: 'A1', name: 'Main', siteId: 'site-a', isActive: true },
    { id: 's2', code: 'A2', name: 'Old', siteId: 'site-a', isActive: false },
    { id: 's3', code: 'B1', name: 'North', siteId: 'site-b', isActive: true },
  ];
  it('are the active stores at the job\'s site', () => {
    expect(toolStoreOptions(stores, 'site-a').map((o) => o.value)).toEqual(['s1']);
  });
  it('keep the line\'s own store when it is changed, even another site\'s or an inactive one', () => {
    expect(toolStoreOptions(stores, 'site-a', 's3').map((o) => o.value)).toEqual(['s1', 's3']);
    expect(toolStoreOptions(stores, 'site-a', 's2').map((o) => o.value)).toEqual(['s1', 's2']);
  });
});
