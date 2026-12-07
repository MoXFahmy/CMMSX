import { describe, expect, it } from 'vitest';
import { MENU_MODULES } from '@/components/menuModules';
import { MODULE_ICONS } from './moduleIcons';
import modules from './modules.json';
import paths from './paths.json';
import type { CaptureUser, Device, GuideFile, Kind, ModuleFile, PathRole, Role } from './types';

/**
 * D41: the guides of Help 1 as the plan lists them. Each guide task adds its rows first (the guide-writing procedure, step 1), so it starts
 * from a failing test. `n` is the plan's number; `area` is the folder under guides/.
 */
type Row = {
  n: number; id: string; area: 'start' | 'help' | 'tech'; kind: Kind; device: Device; module: string; roles: Role[]; routes: string[];
  permissions: string[]; user: CaptureUser;
};

const TECH_ROLES: Role[] = ['technician', 'storekeeper'];

const CATALOGUE: Row[] = [
  { n: 1, id: 'start-technician', area: 'start', kind: 'start', device: 'phone', module: 'help', roles: ['technician'], routes: ['/tech'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 2, id: 'start-engineer', area: 'start', kind: 'start', device: 'desktop', module: 'help', roles: ['engineer'], routes: ['/help/path/:role'], permissions: ['workorders.edit'], user: 'engineer' },
  { n: 3, id: 'start-storekeeper', area: 'start', kind: 'start', device: 'desktop', module: 'help', roles: ['storekeeper'], routes: ['/help/path/:role'], permissions: ['inventory.transact'], user: 'storekeeper' },
  { n: 4, id: 'start-admin', area: 'start', kind: 'start', device: 'desktop', module: 'help', roles: ['admin'], routes: ['/help/path/:role'], permissions: ['users.manage'], user: 'admin' },
  {
    n: 5, id: 'help-use-help', area: 'help', kind: 'learn', device: 'desktop', module: 'help', roles: ['technician', 'engineer', 'storekeeper', 'admin', 'requester'],
    routes: ['/help', '/help/:id', '/help/module/:module', '/help/new'], permissions: [], user: 'engineer',
  },
  { n: 6, id: 'tech-sign-in', area: 'tech', kind: 'task', device: 'phone', module: 'tech', roles: TECH_ROLES, routes: [], permissions: [], user: 'none' },
  { n: 7, id: 'tech-fingerprint', area: 'tech', kind: 'task', device: 'phone', module: 'tech', roles: ['technician'], routes: ['/tech/sync'], permissions: [], user: 'technician' },
  { n: 8, id: 'tech-two-step', area: 'tech', kind: 'task', device: 'phone', module: 'account', roles: TECH_ROLES, routes: ['/tech/sync', '/account/two-step'], permissions: [], user: 'technician' },
  { n: 9, id: 'tech-language', area: 'tech', kind: 'task', device: 'phone', module: 'tech', roles: TECH_ROLES, routes: ['/tech/sync'], permissions: [], user: 'technician' },
  { n: 10, id: 'tech-offline', area: 'tech', kind: 'learn', device: 'phone', module: 'tech', roles: TECH_ROLES, routes: ['/tech', '/tech/sync'], permissions: [], user: 'technician' },
  { n: 11, id: 'tech-shared-phone', area: 'tech', kind: 'task', device: 'phone', module: 'tech', roles: ['technician'], routes: ['/tech'], permissions: [], user: 'technician' },
  {
    n: 12, id: 'tech-help', area: 'tech', kind: 'task', device: 'phone', module: 'help', roles: TECH_ROLES, routes: ['/tech/help', '/tech/help/:id', '/tech/help/new'],
    permissions: [], user: 'technician',
  },
];

/** paths.json, in path order (D28). Later guide tasks append. */
const PATHS: Record<PathRole, string[]> = {
  technician: ['start-technician', 'tech-sign-in', 'tech-fingerprint', 'tech-two-step', 'tech-language', 'tech-offline', 'tech-shared-phone', 'tech-help'],
  engineer: ['start-engineer', 'help-use-help'],
  storekeeper: ['start-storekeeper', 'tech-sign-in', 'tech-two-step', 'tech-language', 'tech-offline', 'tech-help'],
  admin: ['start-admin', 'help-use-help'],
};

/** D27: the modules beyond the menu's 17, in this order after them. */
const EXTRAS = ['failure-modes', 'asset-health', 'permits', 'maps', 'settings', 'account', 'tech', 'help'];

const files = import.meta.glob<GuideFile>('./guides/**/*.json', { eager: true, import: 'default' });
/** The guide files by id, with the folder each sits in. */
const guides = new Map(Object.entries(files).map(([path, g]) => {
  const [, area, name] = /^\.\/guides\/([^/]+)\/([^/]+)\.json$/.exec(path) ?? [];
  return [name, { area, guide: g }];
}));
const moduleList = modules as ModuleFile[];

describe('the guide catalogue (D41)', () => {
  it.each(CATALOGUE)('guide $n, $id, is in its folder with the catalogue\'s fields', (row) => {
    const file = guides.get(row.id);
    expect(file, `guides/${row.area}/${row.id}.json is missing`).toBeDefined();
    const { area, guide } = file!;
    expect({
      n: row.n, id: guide.id, area, kind: guide.kind, device: guide.device, module: guide.module, roles: guide.roles, routes: guide.routes,
      permissions: guide.permissions, user: guide.capture.user,
    }).toEqual(row);
  });

  it('has no guide file the catalogue does not list', () => {
    expect([...guides.keys()].sort()).toEqual(CATALOGUE.map((r) => r.id).sort());
  });

  it('has one file per guide name, so no folder hides a second copy', () => {
    expect(guides.size, 'two guide files share a name in different folders').toBe(Object.keys(files).length);
  });

  it('keeps guides 6 to 49 on the phone and offline, and leaves offline off the first five', () => {
    for (const row of CATALOGUE) {
      const guide = guides.get(row.id)?.guide;
      if (!guide) continue;
      if (row.n >= 6) expect({ id: row.id, device: guide.device, offline: guide.offline }).toEqual({ id: row.id, device: 'phone', offline: true });
      else expect({ id: row.id, offline: guide.offline }).toEqual({ id: row.id, offline: undefined });
    }
  });

  it('holds the role paths in path order', () => {
    expect(paths).toEqual(PATHS);
  });

  it('lists the 25 modules: the menu\'s in menu order, then the extras, each with a menu icon', () => {
    expect(moduleList.map((m) => m.key)).toEqual([...MENU_MODULES.map((m) => m.key), ...EXTRAS]);
    expect(moduleList).toHaveLength(25);
    for (const m of moduleList) expect({ key: m.key, icon: Object.prototype.hasOwnProperty.call(MODULE_ICONS, m.icon) }).toEqual({ key: m.key, icon: true });
  });

  it('gives every guide a module of modules.json', () => {
    const keys = new Set(moduleList.map((m) => m.key));
    for (const [id, { guide }] of guides) expect({ id, module: keys.has(guide.module) }).toEqual({ id, module: true });
  });
});
