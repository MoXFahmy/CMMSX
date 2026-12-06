import { describe, expect, it } from 'vitest';
import { readFileSync } from 'node:fs';
import { assetRows, dayIn, focusFrom, focusJobMissing, inView, IN_VIEW_MAX, notOnMapLink, permitRows, truncatedCap, viewBounds, workRows } from './mapList';
import { workOnMapLink } from '@/pages/work/workSpot';
import i18n from '@/i18n';

/** 0.42.0: the Map page's list beside the map, the record a link focuses on, and where "{0} not on the map" leads. */
const at = (i: number) => ({ id: `r${i}`, point: { lat: 30 + i / 10_000, lng: 31 + i / 10_000 } });
const cairo = { west: 30.9, south: 29.9, east: 31.5, north: 30.5 };

describe('in view', () => {
  it('lists the first 200 in view and says there are more', () => {
    const rows = Array.from({ length: 250 }, (_, i) => at(i));
    const r = inView(rows, cairo);
    expect(IN_VIEW_MAX).toBe(200);
    expect(r.rows).toHaveLength(200);
    expect(r.rows[0].id).toBe('r0');
    expect(r.rows[199].id).toBe('r199');
    expect(r.more).toBe(true);
  });

  it('leaves out what is outside the bounds, and says nothing more when all fit', () => {
    const rows = [at(1), { id: 'alex', point: { lat: 31.2001, lng: 29.9187 } }, at(2)];
    expect(inView(rows, cairo)).toEqual({ rows: [rows[0], rows[2]], more: false });
  });

  it('lists everything (first 200) when the map has no bounds yet (MapLibre could not load)', () => {
    const rows = [at(1), { id: 'alex', point: { lat: 31.2001, lng: 29.9187 } }];
    expect(inView(rows, null).rows).toHaveLength(2);
  });

  it('copes with a view across the 180th meridian', () => {
    const fiji = { id: 'fiji', point: { lat: -17.7, lng: 178.4 } };
    const samoa = { id: 'samoa', point: { lat: -13.8, lng: -172.1 } };
    const cairoRow = at(1);
    expect(inView([fiji, samoa, cairoRow], { west: 170, south: -30, east: -160, north: 0 }).rows).toEqual([fiji, samoa]);
  });
});

describe('the view from MapLibre', () => {
  it('brings longitudes back into -180..180, and takes a view wider than the world as all of it', () => {
    expect(viewBounds(170, -30, 200, 0)).toEqual({ west: 170, south: -30, east: -160, north: 0 });
    expect(viewBounds(-200, -80, 300, 80)).toEqual({ west: -180, south: -80, east: 180, north: 80 });
    expect(viewBounds(30.9, 29.9, 31.5, 30.5)).toEqual(cairo);
  });
});

describe('focus from the address', () => {
  it('reads the asset, location or work order to show', () => {
    expect(focusFrom(new URLSearchParams('?assetId=a1'))).toEqual({ kind: 'asset', id: 'a1' });
    expect(focusFrom(new URLSearchParams('locationId=l1'))).toEqual({ kind: 'location', id: 'l1' });
    expect(focusFrom(new URLSearchParams('workOrderId=w1'))).toEqual({ kind: 'workOrder', id: 'w1' });
  });

  it('is null without one', () => {
    expect(focusFrom(new URLSearchParams(''))).toBeNull();
    expect(focusFrom(new URLSearchParams('assetId='))).toBeNull();
  });
});

// Final review F9: "Show on map" on a work order used to land on nothing for closed work, work of another site than the switch, or a capped job.
describe('a work order shown on the map', () => {
  it('offers the button only for work the map shows, with the job\'s site in the link', () => {
    expect(['Open', 'InProgress', 'OnHold', 'Completed', 'Closed', 'Cancelled'].map((status) => workOnMapLink({ id: 'w1', siteId: 's2', status }))).toEqual([
      '/map?workOrderId=w1&siteId=s2', '/map?workOrderId=w1&siteId=s2', '/map?workOrderId=w1&siteId=s2', null, null, null,
    ]);
    expect(readFileSync(new URL('../work/WorkOrderDetailPage.tsx', import.meta.url), 'utf8')).toContain('to={workOnMapLink(w)!}');
  });

  it('opens the link\'s site for that view, whatever the site switch says', () => {
    expect(focusFrom(new URLSearchParams('workOrderId=w1&siteId=s2'))).toEqual({ kind: 'workOrder', id: 'w1', siteId: 's2' });
    expect(readFileSync(new URL('./MapPage.tsx', import.meta.url), 'utf8')).toContain('useState<string | null>(() => focus?.siteId ?? getSite())');
  });

  it('says so when the job still isn\'t in the answer, once the answer came', () => {
    const focus = { kind: 'workOrder' as const, id: 'w9' };
    expect(focusJobMissing(focus, [{ id: 'w1' }], true)).toBe(true);
    expect(focusJobMissing(focus, [{ id: 'w1' }, { id: 'w9' }], true)).toBe(false);
    expect(focusJobMissing(focus, [], false)).toBe(false); // still loading
    expect(focusJobMissing({ kind: 'asset', id: 'a1' }, [], true)).toBe(false);
    expect([i18n.getFixedT('en')('map.jobNotOnMap'), i18n.getFixedT('ar')('map.jobNotOnMap')]).toEqual(["This job isn't on the map.", 'هذا العمل غير ظاهر على الخريطة.']);
  });
});

describe('rows from the map answers', () => {
  it('turns the tuples into list rows that open their record', () => {
    expect(assetRows([['a1', 'P-01', 30.1, 31.2, 'Active', null]])).toEqual([{ id: 'a1', number: 'P-01', point: { lat: 30.1, lng: 31.2 }, status: 'Active', band: null, to: '/assets/a1' }]);
    expect(workRows([['w1', 'WO-1', 30.1, 31.2, 'Open', 'High', '2026-12-06', true, false, 5]])[0])
      .toEqual({ id: 'w1', number: 'WO-1', point: { lat: 30.1, lng: 31.2 }, status: 'Open', priority: 'High', dueDate: '2026-12-06', overdue: true, assigned: false, src: 5, to: '/work-orders/w1' });
    expect(permitRows([['p1', 'PTW-1', 'w1', 30.1, 31.2, 'Issued', '2026-12-06T14:00:00Z', 1]])[0])
      .toEqual({ id: 'p1', number: 'PTW-1', workOrderId: 'w1', point: { lat: 30.1, lng: 31.2 }, status: 'Issued', validTo: '2026-12-06T14:00:00Z', src: 1, to: '/permits/p1' });
  });
});

describe('caps and the list behind "not on the map"', () => {
  it('names the cap of each layer', () => {
    expect(truncatedCap('assets')).toBe(30_000);
    expect(truncatedCap('work')).toBe(5_000);
    expect(truncatedCap('permits')).toBe(2_000);
  });

  it('counts days in the organization\'s time zone', () => {
    expect(dayIn(new Date('2026-12-06T22:30:00Z'), 'Africa/Cairo')).toBe('2026-12-07');
    expect(dayIn(new Date('2026-12-06T21:30:00Z'), 'Africa/Cairo')).toBe('2026-12-06');
  });

  it('leads to the list with the same filters', () => {
    expect(notOnMapLink('assets', { siteId: 's1' }, '2026-12-06')).toBe('/assets?siteId=s1');
    expect(notOnMapLink('assets', { siteId: null }, '2026-12-06')).toBe('/assets');
    expect(notOnMapLink('permits', { siteId: 's1' }, '2026-12-06')).toBe('/permits?site=s1');
    const work = { siteId: 's1', due: 'week' as const, type: ['Corrective', 'Preventive'], priority: ['High'], tradeId: 't1', teamId: 'tm1', employeeId: 'e1', unassigned: false };
    expect(notOnMapLink('work', work, '2026-12-06'))
      .toBe('/work-orders?siteId=s1&type=Corrective%2CPreventive&priority=High&tradeId=t1&teamId=tm1&assigneeId=e1&dueFrom=2026-12-06&dueTo=2026-12-13');
    expect(notOnMapLink('work', { ...work, due: 'overdue', unassigned: true, employeeId: null, type: [], priority: [], tradeId: null, teamId: null }, '2026-12-06'))
      .toBe('/work-orders?siteId=s1&dueTo=2026-12-05&view=unassigned');
    expect(notOnMapLink('work', { ...work, due: 'today', type: [], priority: [], tradeId: null, teamId: null, employeeId: null }, '2026-12-06'))
      .toBe('/work-orders?siteId=s1&dueFrom=2026-12-06&dueTo=2026-12-06');
  });
});
