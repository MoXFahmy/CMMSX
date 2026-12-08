import { describe, expect, it } from 'vitest';
import { phonePaths, suggestedPath } from './paths';

/** Every permission code (server/FourC.Cmms.Core/Identity/Identity.cs, Permissions.All), as the Administrator role holds them. */
const ALL = [
  'dashboard.view', 'locations.view', 'locations.manage', 'assets.view', 'assets.create', 'assets.edit', 'assets.delete', 'assets.transfer', 'assets.nameplate',
  'fmea.manage', 'people.view', 'people.manage', 'requests.view', 'requests.create', 'requests.manage', 'workorders.view', 'workorders.create', 'workorders.edit',
  'workorders.execute', 'workorders.close', 'workorders.delete', 'workorders.logForOthers', 'permits.manage', 'permits.approve', 'permits.issue', 'pm.view',
  'pm.manage', 'pm.generate', 'meters.record', 'inventory.view', 'inventory.manage', 'inventory.transact', 'inventory.approveLevels', 'purchasing.view',
  'purchasing.create', 'purchasing.approve', 'purchasing.receive', 'purchasing.request', 'purchasing.approveRequests', 'suppliers.manage', 'contracts.view',
  'contracts.manage', 'reports.view', 'users.manage', 'settings.manage', 'dashboards.manage', 'bulletin.manage',
];
/** The five default roles, copied from server/FourC.Cmms.Core/Services/TenantProvisioning.cs:16-25 (DefaultRoles). */
const ROLES: Record<string, string[]> = {
  Administrator: ALL,
  'Maintenance Manager': ALL.filter((c) => c !== 'users.manage' && c !== 'settings.manage'),
  Technician: ['dashboard.view', 'locations.view', 'assets.view', 'people.view', 'requests.view', 'requests.create', 'workorders.view', 'workorders.create',
    'workorders.execute', 'pm.view', 'meters.record', 'inventory.view', 'inventory.transact', 'purchasing.request', 'contracts.view', 'assets.nameplate'],
  Requester: ['requests.create', 'locations.view', 'assets.view'],
  Viewer: ['dashboard.view', 'locations.view', 'assets.view', 'people.view', 'requests.view', 'workorders.view', 'pm.view', 'inventory.view', 'purchasing.view',
    'reports.view', 'contracts.view'],
};
/** The capture's custom role "Store keeper". */
const STORE_KEEPER = ['inventory.view', 'inventory.transact', 'workorders.view'];

describe('the start card and paths (D28, B16, test 20)', () => {
  it('suggests a path for each default role', () => {
    expect(suggestedPath(ROLES.Administrator)).toBe('admin');
    expect(suggestedPath(ROLES['Maintenance Manager'])).toBe('engineer');
    expect(suggestedPath(ROLES.Technician)).toBe('technician');
    expect(suggestedPath(ROLES.Requester)).toBe('engineer');
    expect(suggestedPath(ROLES.Viewer)).toBe('engineer');
  });

  it('suggests the store keeper path, and the technician one offline', () => {
    expect(suggestedPath(STORE_KEEPER)).toBe('storekeeper');
    expect(suggestedPath(null)).toBe('technician');
    expect(suggestedPath([])).toBe('engineer');
  });

  it('shows the store keeper path on the phone for stock without work, and both offline', () => {
    expect(phonePaths(ROLES.Technician)).toEqual(['technician']);
    expect(phonePaths(STORE_KEEPER)).toEqual(['storekeeper', 'technician']);
    expect(phonePaths(null)).toEqual(['technician', 'storekeeper']);
  });
});
