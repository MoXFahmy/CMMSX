import { describe, expect, it } from 'vitest';
import { MENU_MODULES, menuModule } from './menuModules';

// The same list as the server's MenuModules.All (pinned there by RoleHomeTests.Menu_modules_match_the_web_list).
const LIST: [string, string[]][] = [
  ['locations', ['locations.view']],
  ['assets', ['assets.view']],
  ['work-requests', ['requests.create']],
  ['work-orders', ['workorders.view']],
  ['work-groups', ['workorders.view']],
  ['planning', ['workorders.view']],
  ['availability', ['workorders.view']],
  ['timesheet', ['workorders.view']],
  ['pm', ['pm.view']],
  ['contracts', ['contracts.view']],
  ['inventory', ['inventory.view']],
  ['purchasing', ['purchasing.view', 'purchasing.request', 'purchasing.approveRequests']],
  ['approvals', ['purchasing.approve', 'purchasing.approveRequests', 'inventory.approveLevels']],
  ['reports', ['reports.view']],
  ['dashboards', ['dashboard.view']],
  ['budgets', ['reports.view']],
  ['people', ['people.view']],
];

describe('menu modules', () => {
  it('match the server list', () => {
    expect(MENU_MODULES.map((m) => [m.key, m.anyOf])).toEqual(LIST);
  });
  it('shows My approvals to a person holding only inventory.approveLevels (0.38.0)', () => {
    const only = (...perms: string[]) => (p: string) => perms.includes(p);
    const shown = (can: (p: string) => boolean) => menuModule('approvals').anyPerm.some((x) => can(x));
    expect(shown(only('inventory.approveLevels'))).toBe(true);
    expect(shown(only('purchasing.approve'))).toBe(true);
    expect(shown(only('inventory.manage', 'inventory.view'))).toBe(false);
  });
});
