import { describe, expect, it } from 'vitest';
import { doItNowTarget, RECORD_HINTS } from './doItNow';
import type { Guide } from './types';

type G = Pick<Guide, 'device' | 'routes' | 'doItNow' | 'permissions'>;
const g = (over: Partial<G>): G => ({ device: 'desktop', routes: [], permissions: [], ...over });
/** The default Technician role's permissions (TenantProvisioning.cs:19-22). */
const TECHNICIAN = ['dashboard.view', 'locations.view', 'assets.view', 'people.view', 'requests.view', 'requests.create', 'workorders.view', 'workorders.create',
  'workorders.execute', 'pm.view', 'meters.record', 'inventory.view', 'inventory.transact', 'purchasing.request', 'contracts.view', 'assets.nameplate'];

describe('Do it now (D24, D30, D36, test 19)', () => {
  it('goes straight to a route without parameters', () => {
    expect(doItNowTarget(g({ routes: ['/settings/users'] }), '/help/admin-users', TECHNICIAN, 'desktop')).toEqual({ kind: 'go', to: '/settings/users' });
    expect(doItNowTarget(g({ routes: ['/work-orders/:id'], doItNow: '/work-orders' }), '/', TECHNICIAN, 'desktop')).toEqual({ kind: 'go', to: '/work-orders' });
  });

  it('fills a record route from the current screen', () => {
    const job = g({ device: 'phone', routes: ['/tech/jobs/:id'] });
    expect(doItNowTarget(job, '/tech/jobs/42', TECHNICIAN, 'phone')).toEqual({ kind: 'go', to: '/tech/jobs/42' });
  });

  it('sends a record route to its list with a hint when the screen gives no record', () => {
    const job = g({ device: 'phone', routes: ['/tech/jobs/:id'] });
    expect(doItNowTarget(job, '/tech/sync', TECHNICIAN, 'phone')).toEqual({ kind: 'list', to: '/tech', hint: 'help.hint.job' });
    expect(doItNowTarget(g({ routes: ['/work-orders/:id'] }), '/', TECHNICIAN, 'desktop')).toEqual({ kind: 'list', to: '/work-orders', hint: 'help.hint.workOrder' });
    expect(doItNowTarget(g({ routes: ['/purchasing/orders/:id'] }), '/', TECHNICIAN, 'desktop')).toEqual({ kind: 'list', to: '/purchasing/orders', hint: 'help.hint.record' });
  });

  it('knows the phone\'s record lists', () => {
    expect(RECORD_HINTS['/tech/place']).toEqual({ to: '/tech/scan', hint: 'help.hint.place' });
    expect(RECORD_HINTS['/tech/parts']).toEqual({ to: '/tech/stock', hint: 'help.hint.part' });
    expect(RECORD_HINTS['/tech/counts']).toEqual({ to: '/tech/stock', hint: 'help.hint.count' });
    expect(RECORD_HINTS['/tech/nameplate']).toEqual({ to: '/tech/scan', hint: 'help.hint.asset' });
    expect(RECORD_HINTS['/tech/nameplate-reading']).toEqual({ to: '/tech/scan', hint: 'help.hint.asset' });
  });

  it('says to open a phone guide on the phone', () => {
    expect(doItNowTarget(g({ device: 'phone', routes: ['/tech'] }), '/help/tech-start', TECHNICIAN, 'desktop')).toEqual({ kind: 'phone' });
  });

  it('offers no Do it now for a desktop guide read on the phone, whose screens the technician view cannot open (Task 5)', () => {
    expect(doItNowTarget(g({ routes: ['/settings/users'] }), '/tech/help/admin-users', TECHNICIAN, 'phone')).toEqual({ kind: 'none' });
  });

  it('is blocked when the role lacks a permission, except on the phone offline (no permissions known)', () => {
    const close = g({ device: 'phone', routes: ['/tech/jobs/:id'], permissions: ['workorders.close'] });
    expect(doItNowTarget(close, '/tech/jobs/5', TECHNICIAN, 'phone')).toEqual({ kind: 'blocked' });
    expect(doItNowTarget(close, '/tech/jobs/5', null, 'phone')).toEqual({ kind: 'go', to: '/tech/jobs/5' });
  });

  it('has nowhere to go for a guide without a route', () => {
    expect(doItNowTarget(g({ device: 'phone', routes: [] }), '/tech', null, 'phone')).toEqual({ kind: 'none' });
  });
});
