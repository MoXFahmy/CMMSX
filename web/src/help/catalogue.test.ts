import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { MENU_MODULES } from '@/components/menuModules';
import { metaModule, readHelpSources } from '../build/helpContent';
import { EXTRA_MODULES } from './guard';
import { MODULE_ICONS } from './moduleIcons';
import modules from './modules.json';
import paths from './paths.json';
import type { CaptureUser, Device, GuideFile, Kind, ModuleFile, PathRole, Role } from './types';

/** The folders under guides/: Help 1's `start`, `help` and `tech`, then Help 2's, each the first segment of its guides' ids (E4). */
export const AREAS = ['start', 'help', 'tech', 'home', 'dash', 'acct', 'loc', 'map', 'asset', 'health', 'fmea', 'req', 'wo', 'wg', 'permit', 'plan', 'pm', 'inv', 'pur', 'con', 'rep', 'ppl', 'adm'] as const;

/**
 * D41: the guides as the plans list them, Help 1's rows 1–49, then Help 2's from row 50 (E5). Each guide task adds its rows first (the
 * guide-writing procedure, step 1), so it starts from a failing test. `n` is the plan's number; `area` is the folder under guides/.
 */
type Row = {
  n: number; id: string; area: (typeof AREAS)[number]; kind: Kind; device: Device; module: string; roles: Role[]; routes: string[];
  permissions: string[]; user: CaptureUser;
};

/** E4, E5: what a Help 2 row's guide file must be: a desktop guide of 0.46.0, without offline, filed under its id's first segment. */
function help2Problems(row: Pick<Row, 'id'>, file: { area: string; guide: Pick<GuideFile, 'device' | 'offline' | 'since'> } | undefined): string[] {
  if (!file) return [`${row.id}: the file is missing`];
  const out: string[] = [];
  if (file.guide.device !== 'desktop') out.push(`${row.id}: device is ${file.guide.device}, not desktop`);
  if (file.guide.offline !== undefined) out.push(`${row.id}: offline is set; a desktop guide has none`);
  if (file.guide.since !== '0.46.0') out.push(`${row.id}: since is ${file.guide.since}, not 0.46.0`);
  if (file.area !== row.id.split('-')[0]) out.push(`${row.id}: it is in guides/${file.area}, not guides/${row.id.split('-')[0]}`);
  return out;
}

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
  { n: 13, id: 'tech-my-jobs', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 14, id: 'tech-open-job', area: 'tech', kind: 'learn', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 15, id: 'tech-start-job', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 16, id: 'tech-hold-job', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 17, id: 'tech-checklist', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 18, id: 'tech-meter', area: 'tech', kind: 'task', device: 'phone', module: 'assets', roles: ['technician'], routes: ['/tech/place/:kind/:id'], permissions: ['meters.record'], user: 'technician' },
  { n: 19, id: 'tech-photos', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 20, id: 'tech-comment', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 21, id: 'tech-hours', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 22, id: 'tech-downtime', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 23, id: 'tech-ai-fill', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 24, id: 'tech-complete', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 25, id: 'tech-sign-off', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 26, id: 'tech-cancel', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.close'], user: 'engineer' },
  { n: 27, id: 'tech-add-steps', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 28, id: 'tech-new-wo', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/new-work-order'], permissions: ['workorders.create'], user: 'technician' },
  { n: 29, id: 'tech-request-parts', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 30, id: 'tech-parts-ready', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 31, id: 'tech-find-part', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: TECH_ROLES, routes: ['/tech/stock', '/tech/parts/:id'], permissions: ['inventory.view'], user: 'technician' },
  {
    n: 32, id: 'tech-units', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: ['technician'], routes: ['/tech/jobs/:id'],
    permissions: ['workorders.execute', 'inventory.transact'], user: 'technician',
  },
  {
    n: 33, id: 'tech-receive', area: 'tech', kind: 'task', device: 'phone', module: 'purchasing', roles: ['storekeeper'], routes: ['/tech/receive'],
    permissions: ['purchasing.receive'], user: 'storekeeper',
  },
  {
    n: 34, id: 'tech-count', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: ['storekeeper', 'technician'], routes: ['/tech/counts/:id'],
    permissions: ['inventory.transact'], user: 'storekeeper',
  },
  { n: 35, id: 'tech-scan', area: 'tech', kind: 'task', device: 'phone', module: 'assets', roles: ['technician'], routes: ['/tech/scan'], permissions: ['assets.view'], user: 'technician' },
  {
    n: 36, id: 'tech-report', area: 'tech', kind: 'task', device: 'phone', module: 'work-requests', roles: ['technician'], routes: ['/tech/place/:kind/:id'],
    permissions: ['requests.create'], user: 'technician',
  },
  {
    n: 37, id: 'tech-nameplate', area: 'tech', kind: 'task', device: 'phone', module: 'assets', roles: ['technician'],
    routes: ['/tech/nameplate/:assetId', '/tech/nameplate-reading/:id'], permissions: ['assets.nameplate'], user: 'technician',
  },
  { n: 38, id: 'tech-my-day', area: 'tech', kind: 'task', device: 'phone', module: 'timesheet', roles: ['technician'], routes: ['/tech/day'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 39, id: 'tech-safety-steps', area: 'tech', kind: 'task', device: 'phone', module: 'permits', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 40, id: 'tech-permit', area: 'tech', kind: 'task', device: 'phone', module: 'permits', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 41, id: 'tech-lock-apply', area: 'tech', kind: 'task', device: 'phone', module: 'permits', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 42, id: 'tech-lock-check', area: 'tech', kind: 'task', device: 'phone', module: 'permits', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 43, id: 'tech-lock-remove', area: 'tech', kind: 'task', device: 'phone', module: 'permits', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 44, id: 'tech-my-qualifications', area: 'tech', kind: 'learn', device: 'phone', module: 'people', roles: ['technician'], routes: ['/tech/qualifications'], permissions: [], user: 'technician' },
  { n: 45, id: 'tech-tool-out', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['inventory.transact'], user: 'technician' },
  {
    n: 46, id: 'tech-tool-return', area: 'tech', kind: 'task', device: 'phone', module: 'inventory', roles: ['technician'], routes: ['/tech/tools', '/tech/jobs/:id'],
    permissions: ['inventory.transact'], user: 'technician',
  },
  { n: 47, id: 'tech-crew-hours', area: 'tech', kind: 'task', device: 'phone', module: 'work-orders', roles: ['technician'], routes: ['/tech/jobs/:id'], permissions: ['workorders.execute'], user: 'technician' },
  { n: 48, id: 'tech-map', area: 'tech', kind: 'learn', device: 'phone', module: 'maps', roles: ['technician'], routes: ['/tech'], permissions: ['workorders.view'], user: 'technician' },
  { n: 49, id: 'tech-gps', area: 'tech', kind: 'task', device: 'phone', module: 'maps', roles: ['technician'], routes: ['/tech/place/:kind/:id'], permissions: ['assets.edit'], user: 'engineer' },
  // Help 2 (0.46.0), row = 49 + the spec's number (E5).
  { n: 50, id: 'home-overview', area: 'home', kind: 'learn', device: 'desktop', module: 'dashboards', roles: ['engineer', 'storekeeper', 'admin'], routes: ['/'], permissions: [], user: 'engineer' },
  { n: 51, id: 'dash-make', area: 'dash', kind: 'task', device: 'desktop', module: 'dashboards', roles: ['engineer'], routes: ['/dashboards'], permissions: ['dashboards.manage'], user: 'engineer' },
  { n: 52, id: 'dash-cards', area: 'dash', kind: 'task', device: 'desktop', module: 'dashboards', roles: ['engineer'], routes: ['/dashboards/:id'], permissions: ['dashboards.manage'], user: 'engineer' },
  {
    n: 53, id: 'acct-security', area: 'acct', kind: 'task', device: 'desktop', module: 'account', roles: ['technician', 'engineer', 'storekeeper', 'admin', 'requester'],
    routes: ['/account/two-step'], permissions: [], user: 'engineer',
  },
  {
    n: 54, id: 'acct-language', area: 'acct', kind: 'task', device: 'desktop', module: 'account', roles: ['technician', 'engineer', 'storekeeper', 'admin', 'requester'],
    routes: ['/'], permissions: [], user: 'engineer',
  },
  { n: 55, id: 'loc-overview', area: 'loc', kind: 'learn', device: 'desktop', module: 'locations', roles: ['engineer', 'admin'], routes: ['/locations'], permissions: ['locations.view'], user: 'engineer' },
  { n: 56, id: 'loc-add', area: 'loc', kind: 'task', device: 'desktop', module: 'locations', roles: ['engineer', 'admin'], routes: ['/locations'], permissions: ['locations.manage'], user: 'engineer' },
  { n: 57, id: 'map-view', area: 'map', kind: 'learn', device: 'desktop', module: 'maps', roles: ['engineer'], routes: ['/map'], permissions: ['assets.view'], user: 'engineer' },
  {
    n: 58, id: 'map-place', area: 'map', kind: 'task', device: 'desktop', module: 'maps', roles: ['engineer', 'admin'], routes: ['/assets/:id/edit', '/locations', '/settings/import'],
    permissions: ['assets.edit'], user: 'admin',
  },
  { n: 59, id: 'asset-overview', area: 'asset', kind: 'learn', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'], permissions: ['assets.view'], user: 'engineer' },
  { n: 60, id: 'asset-add', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets', '/assets/new'], permissions: ['assets.create'], user: 'engineer' },
  {
    n: 61, id: 'asset-edit-move', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id', '/assets/:id/edit'],
    permissions: ['assets.edit', 'assets.transfer'], user: 'engineer',
  },
  { n: 62, id: 'asset-components', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'], permissions: ['assets.create'], user: 'engineer' },
  {
    n: 63, id: 'asset-specs', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'],
    permissions: ['assets.edit', 'assets.nameplate'], user: 'engineer',
  },
  { n: 64, id: 'asset-measurements', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'], permissions: ['meters.record'], user: 'engineer' },
  { n: 65, id: 'asset-downtime', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'], permissions: ['assets.edit'], user: 'engineer' },
  {
    n: 66, id: 'asset-history', area: 'asset', kind: 'learn', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'],
    permissions: ['assets.view', 'workorders.view'], user: 'engineer',
  },
  {
    n: 67, id: 'asset-parts-files', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'],
    permissions: ['assets.edit'], user: 'engineer',
  },
  { n: 68, id: 'asset-compare', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/compare', '/assets'], permissions: ['assets.view'], user: 'engineer' },
  {
    n: 69, id: 'asset-labels', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer', 'admin'], routes: ['/assets', '/locations'],
    permissions: ['assets.edit'], user: 'engineer',
  },
  { n: 70, id: 'asset-safety', area: 'asset', kind: 'task', device: 'desktop', module: 'assets', roles: ['engineer'], routes: ['/assets/:id'], permissions: ['permits.manage'], user: 'engineer' },
  {
    n: 71, id: 'health-read', area: 'health', kind: 'learn', device: 'desktop', module: 'asset-health', roles: ['engineer'], routes: ['/assets/health', '/assets/:id'],
    permissions: ['assets.view'], user: 'engineer',
  },
  {
    n: 72, id: 'fmea-overview', area: 'fmea', kind: 'learn', device: 'desktop', module: 'failure-modes', roles: ['engineer'], routes: ['/failure-modes'],
    permissions: ['assets.view'], user: 'engineer',
  },
  {
    n: 73, id: 'fmea-rate', area: 'fmea', kind: 'task', device: 'desktop', module: 'failure-modes', roles: ['engineer'], routes: ['/failure-modes/:categoryId'],
    permissions: ['fmea.manage'], user: 'engineer',
  },
  {
    n: 74, id: 'fmea-ai', area: 'fmea', kind: 'task', device: 'desktop', module: 'failure-modes', roles: ['engineer'], routes: ['/failure-modes/:categoryId'],
    permissions: ['fmea.manage'], user: 'engineer',
  },
  {
    n: 75, id: 'fmea-template', area: 'fmea', kind: 'task', device: 'desktop', module: 'failure-modes', roles: ['engineer'], routes: ['/failure-modes/:categoryId'],
    permissions: ['fmea.manage', 'pm.manage'], user: 'engineer',
  },
  {
    n: 76, id: 'fmea-manual', area: 'fmea', kind: 'task', device: 'desktop', module: 'failure-modes', roles: ['engineer'], routes: ['/failure-modes/:categoryId'],
    permissions: ['fmea.manage', 'pm.manage'], user: 'engineer',
  },
  // Row 77: requests.create, not requests.view, so the requester's capture role holds it (the menu shows Work Requests with requests.create).
  // Row 80 is maintenance-side: seeing other people's requests and posting on their threads needs requests.view (WorkRequestEndpoints.cs VisibleAsync).
  {
    n: 77, id: 'req-overview', area: 'req', kind: 'learn', device: 'desktop', module: 'work-requests', roles: ['engineer', 'requester'], routes: ['/work-requests'],
    permissions: ['requests.create'], user: 'engineer',
  },
  {
    n: 78, id: 'req-submit', area: 'req', kind: 'task', device: 'desktop', module: 'work-requests', roles: ['requester', 'engineer'], routes: ['/work-requests'],
    permissions: ['requests.create'], user: 'requester',
  },
  {
    n: 79, id: 'req-review', area: 'req', kind: 'task', device: 'desktop', module: 'work-requests', roles: ['engineer'], routes: ['/work-requests'],
    permissions: ['requests.manage'], user: 'engineer',
  },
  {
    n: 80, id: 'req-follow', area: 'req', kind: 'task', device: 'desktop', module: 'work-requests', roles: ['engineer'], routes: ['/work-requests'],
    permissions: ['requests.view'], user: 'engineer',
  },
  {
    n: 81, id: 'wo-overview', area: 'wo', kind: 'learn', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders', '/work-orders/:id'],
    permissions: ['workorders.view'], user: 'engineer',
  },
  {
    n: 82, id: 'wo-create', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/new', '/work-orders'],
    permissions: ['workorders.create'], user: 'engineer',
  },
  {
    n: 83, id: 'wo-assign', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id/edit', '/work-orders/:id'],
    permissions: ['workorders.edit'], user: 'engineer',
  },
  {
    n: 84, id: 'wo-find', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders'],
    permissions: ['workorders.view'], user: 'engineer',
  },
  {
    n: 85, id: 'wo-tasks', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.execute'], user: 'engineer',
  },
  {
    n: 86, id: 'wo-parts', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.edit', 'inventory.transact'], user: 'engineer',
  },
  {
    n: 87, id: 'wo-labor', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.execute'], user: 'engineer',
  },
  {
    n: 88, id: 'wo-contractors', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.edit'], user: 'engineer',
  },
  {
    n: 89, id: 'wo-costs', area: 'wo', kind: 'learn', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.view'], user: 'engineer',
  },
  {
    n: 90, id: 'wo-complete', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.execute', 'workorders.close'], user: 'engineer',
  },
  {
    n: 91, id: 'wo-hold', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.execute', 'workorders.close'], user: 'engineer',
  },
  {
    n: 92, id: 'wo-print', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.view'], user: 'engineer',
  },
  {
    n: 93, id: 'wo-safety', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.edit', 'workorders.execute'], user: 'engineer',
  },
  {
    n: 94, id: 'wo-qualifications', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.edit', 'people.view'], user: 'engineer',
  },
  {
    n: 95, id: 'wo-tools', area: 'wo', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['engineer'], routes: ['/work-orders/:id'],
    permissions: ['workorders.edit', 'inventory.view', 'inventory.transact'], user: 'engineer',
  },
  {
    n: 96, id: 'wg-create', area: 'wg', kind: 'task', device: 'desktop', module: 'work-groups', roles: ['engineer'], routes: ['/work-groups', '/pm/schedules/new'],
    permissions: ['pm.manage', 'workorders.view'], user: 'engineer',
  },
  {
    n: 97, id: 'wg-track', area: 'wg', kind: 'task', device: 'desktop', module: 'work-groups', roles: ['engineer'], routes: ['/work-groups/:id'],
    permissions: ['workorders.edit', 'workorders.execute'], user: 'engineer',
  },
  { n: 98, id: 'permit-overview', area: 'permit', kind: 'learn', device: 'desktop', module: 'permits', roles: ['engineer'], routes: ['/permits'], permissions: ['workorders.view'], user: 'engineer' },
  { n: 99, id: 'permit-request', area: 'permit', kind: 'task', device: 'desktop', module: 'permits', roles: ['engineer'], routes: ['/work-orders/:id'], permissions: ['workorders.execute'], user: 'engineer' },
  {
    n: 100, id: 'permit-issue', area: 'permit', kind: 'task', device: 'desktop', module: 'permits', roles: ['engineer'], routes: ['/permits/:id'],
    permissions: ['permits.approve', 'permits.issue'], user: 'engineer',
  },
  { n: 101, id: 'permit-suspend', area: 'permit', kind: 'task', device: 'desktop', module: 'permits', roles: ['engineer'], routes: ['/permits/:id'], permissions: ['permits.issue'], user: 'engineer' },
  { n: 102, id: 'permit-board', area: 'permit', kind: 'task', device: 'desktop', module: 'permits', roles: ['engineer'], routes: ['/permits/board'], permissions: ['workorders.view'], user: 'engineer' },
  { n: 103, id: 'permit-print', area: 'permit', kind: 'task', device: 'desktop', module: 'permits', roles: ['engineer'], routes: ['/permits/:id'], permissions: ['workorders.view'], user: 'engineer' },
  { n: 104, id: 'plan-board', area: 'plan', kind: 'task', device: 'desktop', module: 'planning', roles: ['engineer'], routes: ['/planning'], permissions: ['workorders.edit'], user: 'engineer' },
  { n: 105, id: 'plan-crew', area: 'plan', kind: 'task', device: 'desktop', module: 'planning', roles: ['engineer'], routes: ['/planning'], permissions: ['workorders.edit'], user: 'engineer' },
  {
    n: 106, id: 'plan-availability', area: 'plan', kind: 'task', device: 'desktop', module: 'availability', roles: ['engineer', 'admin'],
    routes: ['/planning/availability', '/settings/availability-types'], permissions: ['workorders.edit'], user: 'admin',
  },
  {
    n: 107, id: 'plan-timesheet', area: 'plan', kind: 'task', device: 'desktop', module: 'timesheet', roles: ['engineer'], routes: ['/planning/timesheet'],
    permissions: ['workorders.edit', 'workorders.execute'], user: 'engineer',
  },
  { n: 108, id: 'plan-map', area: 'plan', kind: 'task', device: 'desktop', module: 'planning', roles: ['engineer'], routes: ['/map'], permissions: ['workorders.edit'], user: 'engineer' },
  {
    n: 109, id: 'pm-overview', area: 'pm', kind: 'learn', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm', '/pm/schedules', '/pm/schedules/:id'],
    permissions: ['pm.view'], user: 'engineer',
  },
  { n: 110, id: 'pm-template', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/tasks', '/pm/templates/:id'], permissions: ['pm.manage'], user: 'engineer' },
  {
    n: 111, id: 'pm-time', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/schedules/new', '/pm/schedules/:id', '/pm/schedules'],
    permissions: ['pm.manage'], user: 'engineer',
  },
  {
    n: 112, id: 'pm-meter', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/schedules/new', '/pm/schedules/:id', '/pm/meters'],
    permissions: ['pm.manage'], user: 'engineer',
  },
  {
    n: 113, id: 'pm-groups', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/schedules/new', '/pm/schedules/:id'],
    permissions: ['pm.manage'], user: 'engineer',
  },
  { n: 114, id: 'pm-calendars', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer', 'admin'], routes: ['/pm/calendars'], permissions: ['pm.manage'], user: 'engineer' },
  { n: 115, id: 'pm-generate', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/generate'], permissions: ['pm.generate'], user: 'engineer' },
  { n: 116, id: 'pm-forecast', area: 'pm', kind: 'learn', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/forecast'], permissions: ['pm.view'], user: 'engineer' },
  { n: 117, id: 'pm-review', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/review'], permissions: ['pm.manage'], user: 'engineer' },
  {
    n: 118, id: 'pm-points', area: 'pm', kind: 'task', device: 'desktop', module: 'pm', roles: ['engineer'], routes: ['/pm/points', '/pm/meters'],
    permissions: ['pm.manage', 'meters.record'], user: 'engineer',
  },
  {
    n: 119, id: 'inv-overview', area: 'inv', kind: 'learn', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory', '/inventory/parts', '/inventory/groups'],
    permissions: ['inventory.view'], user: 'storekeeper',
  },
  {
    n: 120, id: 'inv-part', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/parts/new', '/inventory/parts', '/inventory/parts/:id/edit'],
    permissions: ['inventory.manage'], user: 'storekeeper',
  },
  {
    n: 121, id: 'inv-stores', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['admin'], routes: ['/inventory/stores', '/settings/units', '/settings/inventory'],
    permissions: ['inventory.manage', 'settings.manage'], user: 'admin',
  },
  {
    n: 122, id: 'inv-receive', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/parts/:id', '/inventory/transactions'],
    permissions: ['inventory.transact'], user: 'storekeeper',
  },
  {
    n: 123, id: 'inv-issue', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/parts', '/inventory/parts/:id'],
    permissions: ['inventory.transact'], user: 'storekeeper',
  },
  { n: 124, id: 'inv-transfer', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/transfers'], permissions: ['inventory.transact'], user: 'storekeeper' },
  { n: 125, id: 'inv-shortages', area: 'inv', kind: 'learn', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/shortages'], permissions: ['inventory.view'], user: 'storekeeper' },
  { n: 126, id: 'inv-pick', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/pick-lists'], permissions: ['inventory.transact'], user: 'storekeeper' },
  { n: 127, id: 'inv-count', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/counts'], permissions: ['inventory.transact'], user: 'storekeeper' },
  { n: 128, id: 'inv-cycle', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/cycle-counts'], permissions: ['inventory.transact'], user: 'storekeeper' },
  // Task 14 (G9). inv-stock-take, inv-units: the screens gate on inventory.transact, not inventory.manage (the brief's), so that is what they need.
  { n: 129, id: 'inv-stock-take', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/stock-take'], permissions: ['inventory.transact'], user: 'storekeeper' },
  {
    n: 130, id: 'inv-levels', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper', 'engineer'], routes: ['/inventory/stock-levels', '/inventory/parts/:id'],
    permissions: ['inventory.manage'], user: 'storekeeper',
  },
  { n: 131, id: 'inv-kits', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/parts/:id'], permissions: ['inventory.manage'], user: 'storekeeper' },
  {
    n: 132, id: 'inv-units', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/units', '/inventory/parts/:id'],
    permissions: ['inventory.transact'], user: 'storekeeper',
  },
  { n: 133, id: 'inv-tools', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/tools'], permissions: ['inventory.transact'], user: 'storekeeper' },
  {
    n: 134, id: 'inv-undo', area: 'inv', kind: 'task', device: 'desktop', module: 'inventory', roles: ['storekeeper'], routes: ['/inventory/stock-changes/:id', '/inventory/stock-levels'],
    permissions: ['inventory.manage'], user: 'storekeeper',
  },
  {
    n: 135, id: 'pur-overview', area: 'pur', kind: 'learn', device: 'desktop', module: 'purchasing', roles: ['storekeeper', 'engineer'], routes: ['/purchasing', '/purchasing/requests'],
    permissions: ['purchasing.view'], user: 'storekeeper',
  },
  {
    n: 136, id: 'pur-request', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['engineer', 'storekeeper'],
    routes: ['/purchasing/requests/new', '/purchasing/requests', '/purchasing/requests/:id', '/purchasing/requests/:id/edit'], permissions: ['purchasing.request'], user: 'storekeeper',
  },
  {
    n: 137, id: 'pur-approve', area: 'pur', kind: 'task', device: 'desktop', module: 'approvals', roles: ['engineer', 'admin'], routes: ['/approvals', '/purchasing/requests/:id', '/purchasing/orders/:id'],
    permissions: ['purchasing.approveRequests', 'purchasing.approve'], user: 'engineer',
  },
  { n: 138, id: 'pur-proposal', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['storekeeper'], routes: ['/purchasing/proposal'], permissions: ['purchasing.create'], user: 'storekeeper' },
  {
    n: 139, id: 'pur-order', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['storekeeper'],
    routes: ['/purchasing/orders/new', '/purchasing/orders', '/purchasing/orders/:id/edit'], permissions: ['purchasing.create'], user: 'storekeeper',
  },
  { n: 140, id: 'pur-send', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['storekeeper'], routes: ['/purchasing/orders/:id'], permissions: ['purchasing.create'], user: 'storekeeper' },
  { n: 141, id: 'pur-receive', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['storekeeper'], routes: ['/purchasing/orders/:id'], permissions: ['purchasing.receive'], user: 'storekeeper' },
  // Task 15 (G10). pur-suppliers: companies and contractor categories both gate on suppliers.manage (ContractorEndpoints.cs, SettingsPage.tsx), not
  // settings.manage (the brief's), so the storekeeper, who has no settings.manage, keeps its place in roles.
  {
    n: 142, id: 'pur-suppliers', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['storekeeper', 'admin'],
    routes: ['/purchasing/companies', '/settings/contractor-categories'], permissions: ['suppliers.manage'], user: 'admin',
  },
  { n: 143, id: 'pur-levels', area: 'pur', kind: 'task', device: 'desktop', module: 'purchasing', roles: ['admin'], routes: ['/settings/purchasing'], permissions: ['settings.manage'], user: 'admin' },
  {
    n: 144, id: 'con-add', area: 'con', kind: 'task', device: 'desktop', module: 'contracts', roles: ['engineer', 'admin'],
    routes: ['/contracts/new', '/contracts', '/contracts/:id', '/contracts/:id/edit', '/settings/contract-types', '/settings/contracts'], permissions: ['contracts.manage'], user: 'admin',
  },
  // Task 16 (G11): reports, budgets and people.
  {
    n: 145, id: 'rep-overview', area: 'rep', kind: 'learn', device: 'desktop', module: 'reports', roles: ['engineer', 'storekeeper', 'admin'],
    routes: ['/reports'], permissions: ['reports.view'], user: 'engineer',
  },
  { n: 146, id: 'rep-run', area: 'rep', kind: 'task', device: 'desktop', module: 'reports', roles: ['engineer'], routes: ['/reports/:key'], permissions: ['reports.view'], user: 'engineer' },
  {
    n: 147, id: 'rep-schedule', area: 'rep', kind: 'task', device: 'desktop', module: 'reports', roles: ['engineer', 'admin'],
    routes: ['/reports', '/reports/:key', '/reports/schedules'], permissions: ['reports.view', 'dashboards.manage'], user: 'engineer',
  },
  { n: 148, id: 'rep-kpis', area: 'rep', kind: 'learn', device: 'desktop', module: 'reports', roles: ['engineer'], routes: ['/reports/kpis'], permissions: ['reports.view'], user: 'engineer' },
  {
    n: 149, id: 'rep-budgets', area: 'rep', kind: 'task', device: 'desktop', module: 'budgets', roles: ['admin'],
    routes: ['/reports/budgets', '/settings/cost-centres'], permissions: ['reports.view', 'settings.manage'], user: 'admin',
  },
  {
    n: 150, id: 'rep-safety-people', area: 'rep', kind: 'learn', device: 'desktop', module: 'reports', roles: ['engineer'],
    routes: ['/reports/:key'], permissions: ['reports.view', 'workorders.view', 'people.view'], user: 'engineer',
  },
  { n: 151, id: 'ppl-add', area: 'ppl', kind: 'task', device: 'desktop', module: 'people', roles: ['admin', 'engineer'], routes: ['/people'], permissions: ['people.manage'], user: 'admin' },
  { n: 152, id: 'ppl-teams', area: 'ppl', kind: 'task', device: 'desktop', module: 'people', roles: ['engineer', 'admin'], routes: ['/people'], permissions: ['people.manage'], user: 'admin' },
  {
    n: 153, id: 'ppl-qualifications', area: 'ppl', kind: 'task', device: 'desktop', module: 'people', roles: ['engineer', 'admin'],
    routes: ['/people'], permissions: ['people.manage'], user: 'admin',
  },
  // Task 17 (G12, 105–114): administration, part 1. adm-codes is the admin's only (the engineer has no settings.manage); adm-bulletin is
  // the engineer's too (Maintenance Manager holds bulletin.manage, TenantProvisioning.cs:17); adm-lists also needs assets.edit, which
  // brands and asset groups check (BrandEndpoints.cs:36, AssetGroupEndpoints.cs:52).
  {
    n: 154, id: 'adm-organization', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/organization'],
    permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 155, id: 'adm-users', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/users'],
    permissions: ['users.manage'], user: 'admin',
  },
  {
    n: 156, id: 'adm-roles', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/roles'],
    permissions: ['users.manage'], user: 'admin',
  },
  {
    n: 157, id: 'adm-categories', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'],
    routes: ['/settings/categories', '/settings/fields'], permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 158, id: 'adm-codes', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'],
    routes: ['/settings/symptoms', '/settings/failure-codes', '/settings/remedies'], permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 159, id: 'adm-request-types', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'],
    routes: ['/settings/request-types', '/settings/cancel-reasons'], permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 160, id: 'adm-lists', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'],
    routes: ['/settings/lists', '/settings/brands', '/settings/asset-groups'], permissions: ['settings.manage', 'assets.edit'], user: 'admin',
  },
  {
    n: 161, id: 'adm-notifications', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/notifications'],
    permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 162, id: 'adm-bulletin', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin', 'engineer'], routes: ['/settings/bulletin'],
    permissions: ['bulletin.manage'], user: 'admin',
  },
  {
    n: 163, id: 'adm-import', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/import'],
    permissions: ['settings.manage'], user: 'admin',
  },
  // Task 18 (G13, 115–123): administration, part 2. adm-security and adm-activity also need users.manage (the devices list and the access
  // reviews check it, DeviceEndpoints.cs:68, AccessReviews.cs:55), and adm-api-keys needs only users.manage (ApiKeyEndpoints.cs:16, the
  // tab's own rule, SettingsPage.tsx:105). adm-permits needs permits.manage (SafetyLibraryEndpoints.cs) and adm-qualifications people.manage.
  {
    n: 164, id: 'adm-print', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/print-layouts'],
    permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 165, id: 'adm-security', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/security', '/settings/devices'],
    permissions: ['settings.manage', 'users.manage'], user: 'admin',
  },
  {
    n: 166, id: 'adm-activity', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'],
    routes: ['/settings/activity', '/settings/security/access-reviews/:id'], permissions: ['settings.manage', 'users.manage'], user: 'admin',
  },
  {
    n: 167, id: 'adm-api-keys', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/api-keys'],
    permissions: ['users.manage'], user: 'admin',
  },
  {
    n: 168, id: 'adm-data', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/storage', '/settings/your-data'],
    permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 169, id: 'adm-ai', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/ai-usage'],
    permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 170, id: 'adm-tuning', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'],
    routes: ['/settings/asset-health', '/settings/stock-optimisation'], permissions: ['settings.manage'], user: 'admin',
  },
  {
    n: 171, id: 'adm-permits', area: 'adm', kind: 'task', device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/safety'],
    permissions: ['permits.manage'], user: 'admin',
  },
  {
    n: 172, id: 'adm-qualifications', area: 'adm', kind: 'task', device: 'desktop', module: 'people', roles: ['admin'], routes: ['/people'],
    permissions: ['people.manage'], user: 'admin',
  },
];

/** paths.json, in path order (D28). Later guide tasks append. */
const PATHS: Record<PathRole, string[]> = {
  technician: ['start-technician', 'tech-sign-in', 'tech-fingerprint', 'tech-two-step', 'tech-language', 'tech-offline', 'tech-shared-phone', 'tech-help',
    'tech-my-jobs', 'tech-open-job', 'tech-start-job', 'tech-hold-job', 'tech-checklist', 'tech-meter', 'tech-photos', 'tech-comment',
    'tech-hours', 'tech-downtime', 'tech-ai-fill', 'tech-complete', 'tech-sign-off', 'tech-cancel', 'tech-add-steps', 'tech-new-wo',
    'tech-request-parts', 'tech-parts-ready', 'tech-find-part', 'tech-units', 'tech-count', 'tech-scan', 'tech-report', 'tech-nameplate', 'tech-my-day',
    'tech-safety-steps', 'tech-permit', 'tech-lock-apply', 'tech-lock-check', 'tech-lock-remove', 'tech-my-qualifications', 'tech-tool-out', 'tech-tool-return',
    'tech-crew-hours', 'tech-map', 'tech-gps'],
  engineer: [
    'start-engineer', 'help-use-help', 'home-overview', 'wo-overview', 'wo-create', 'wo-assign', 'wo-find', 'wo-complete', 'req-review', 'plan-board',
    'pm-overview', 'pm-template', 'pm-time', 'pm-generate', 'asset-overview', 'health-read', 'permit-overview', 'permit-request', 'permit-issue',
    'rep-overview', 'rep-run', 'loc-overview', 'loc-add', 'asset-add', 'asset-edit-move', 'asset-components', 'asset-specs', 'asset-measurements',
    'asset-downtime', 'asset-history', 'asset-parts-files', 'asset-compare', 'asset-labels', 'asset-safety', 'req-overview', 'req-submit', 'req-follow',
    'wo-tasks', 'wo-parts', 'wo-labor', 'wo-contractors', 'wo-costs', 'wo-hold', 'wo-print', 'wo-safety', 'wo-qualifications', 'wo-tools', 'wg-create',
    'wg-track', 'plan-crew', 'plan-map', 'plan-availability', 'plan-timesheet', 'pm-meter', 'pm-groups', 'pm-calendars', 'pm-forecast', 'pm-review',
    'pm-points', 'con-add', 'inv-levels', 'pur-overview', 'pur-request', 'pur-approve', 'rep-schedule', 'rep-kpis', 'rep-safety-people', 'dash-make',
    'dash-cards', 'ppl-add', 'ppl-teams', 'ppl-qualifications', 'fmea-overview', 'fmea-rate', 'fmea-ai', 'fmea-template', 'fmea-manual',
    'permit-suspend', 'permit-board', 'permit-print', 'map-view', 'map-place', 'adm-bulletin', 'acct-security', 'acct-language'
  ],
  storekeeper: [
    'start-storekeeper', 'inv-overview', 'inv-part', 'inv-receive', 'inv-issue', 'inv-pick', 'inv-count', 'inv-cycle', 'inv-stock-take', 'inv-levels',
    'pur-overview', 'pur-request', 'pur-proposal', 'pur-order', 'pur-send', 'pur-receive', 'inv-units', 'inv-tools', 'inv-undo', 'inv-transfer',
    'inv-shortages', 'inv-kits', 'pur-suppliers', 'rep-overview', 'home-overview', 'acct-security', 'acct-language', 'tech-sign-in', 'tech-two-step',
    'tech-language', 'tech-offline', 'tech-help', 'tech-find-part', 'tech-receive', 'tech-count'
  ],
  admin: [
    'start-admin', 'help-use-help', 'adm-organization', 'adm-users', 'adm-roles', 'adm-categories', 'adm-codes', 'adm-request-types', 'adm-lists',
    'adm-notifications', 'adm-import', 'adm-security', 'adm-activity', 'adm-bulletin', 'adm-print', 'adm-api-keys', 'adm-data', 'adm-ai', 'adm-tuning',
    'adm-permits', 'adm-qualifications', 'loc-overview', 'loc-add', 'asset-labels', 'plan-availability', 'pm-calendars', 'con-add', 'inv-stores',
    'pur-suppliers', 'pur-levels', 'pur-approve', 'rep-overview', 'rep-schedule', 'home-overview', 'rep-budgets', 'ppl-add', 'ppl-teams',
    'ppl-qualifications', 'map-place', 'acct-security', 'acct-language'
  ],
};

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

  it('numbers the rows 1..N in order, with no gap or repeat (E5)', () => {
    expect(CATALOGUE.length).toBeGreaterThanOrEqual(49);
    expect(CATALOGUE.map((r) => r.n)).toEqual(Array.from({ length: CATALOGUE.length }, (_, i) => i + 1));
  });

  it('files every row under one of the areas (E4)', () => {
    for (const row of CATALOGUE) expect(AREAS, row.id).toContain(row.area);
  });

  it('has the 172 guides of Help 1 and Help 2 (Task 18, E5), and uses every area', () => {
    expect(CATALOGUE.length).toBe(172);
    expect(CATALOGUE.map((r) => r.n)).toEqual(Array.from({ length: 172 }, (_, i) => i + 1));
    const used = new Set(CATALOGUE.map((r) => r.area));
    expect(AREAS.filter((a) => !used.has(a))).toEqual([]);
  });

  it('keeps every Help 2 guide (row 50 on) on the desktop, without offline, since 0.46.0, under its id\'s first segment (E4)', () => {
    expect(CATALOGUE.filter((r) => r.n >= 50).flatMap((r) => help2Problems(r, guides.get(r.id)))).toEqual([]);
  });

  it('proof: the Help 2 rule names a phone guide, an offline one, an older one and a misfiled one', () => {
    const ok = { area: 'wo', guide: { device: 'desktop' as const, offline: undefined, since: '0.46.0' } };
    expect(help2Problems({ id: 'wo-create' }, ok)).toEqual([]);
    expect(help2Problems({ id: 'wo-create' }, undefined)).toEqual(['wo-create: the file is missing']);
    expect(help2Problems({ id: 'wo-create' }, { area: 'tech', guide: { device: 'phone', offline: true, since: '0.43.0' } })).toEqual([
      'wo-create: device is phone, not desktop',
      'wo-create: offline is set; a desktop guide has none',
      'wo-create: since is 0.43.0, not 0.46.0',
      'wo-create: it is in guides/tech, not guides/wo',
    ]);
  });

  it('has no guide file the catalogue does not list', () => {
    expect([...guides.keys()].sort()).toEqual(CATALOGUE.map((r) => r.id).sort());
  });

  it('has one file per guide name, so no folder hides a second copy', () => {
    expect(guides.size, 'two guide files share a name in different folders').toBe(Object.keys(files).length);
  });

  it('finds the asset guides\' capture scripts and the sample datasheet they upload (Task 7, E10, E11)', () => {
    const shots = (p: string) => fileURLToPath(new URL(`../../../scripts/help-shots/${p}`, import.meta.url));
    for (const id of ['asset-specs', 'asset-parts-files']) {
      const script = guides.get(id)?.guide.capture.script;
      expect({ id, script }).toEqual({ id, script: `scenarios/${id}.mjs` });
      expect(existsSync(shots(script!)), `${id}: scripts/help-shots/${script} is missing`).toBe(true);
    }
    const pdf = shots('files/pump-datasheet.pdf');
    expect(existsSync(pdf), 'scripts/help-shots/files/pump-datasheet.pdf is missing').toBe(true);
    expect(readFileSync(pdf).subarray(0, 5).toString('latin1')).toBe('%PDF-');
  });

  it('finds fmea-manual\'s capture script and the sample manual it uploads (Task 8, E10, E11)', () => {
    const shots = (p: string) => fileURLToPath(new URL(`../../../scripts/help-shots/${p}`, import.meta.url));
    const script = guides.get('fmea-manual')?.guide.capture.script;
    expect(script).toBe('scenarios/fmea-manual.mjs');
    expect(existsSync(shots(script!)), `scripts/help-shots/${script} is missing`).toBe(true);
    const pdf = shots('files/pump-manual.pdf');
    expect(existsSync(pdf), 'scripts/help-shots/files/pump-manual.pdf is missing').toBe(true);
    expect(readFileSync(pdf).subarray(0, 5).toString('latin1')).toBe('%PDF-');
  });

  it('finds adm-import\'s capture script and its three-asset sheet with latitude and longitude (Task 17, E10, E11, E27)', () => {
    const shots = (p: string) => fileURLToPath(new URL(`../../../scripts/help-shots/${p}`, import.meta.url));
    const script = guides.get('adm-import')?.guide.capture.script;
    expect(script).toBe('scenarios/adm-import.mjs');
    expect(existsSync(shots(script!)), `scripts/help-shots/${script} is missing`).toBe(true);
    const csv = shots('files/adm-import-assets.csv');
    expect(existsSync(csv), 'scripts/help-shots/files/adm-import-assets.csv is missing').toBe(true);
    const [header, ...rows] = readFileSync(csv, 'utf8').split(/\r?\n/).filter((line) => line.trim() !== '');
    const columns = header.split(',').map((c) => c.trim().toLowerCase());
    expect(columns).toEqual(expect.arrayContaining(['latitude', 'longitude']));
    expect(rows).toHaveLength(3);
  });

  it('keeps guides 6 to 49 on the phone and offline, and leaves offline off the first five', () => {
    for (const row of CATALOGUE) {
      const guide = guides.get(row.id)?.guide;
      if (!guide) continue;
      if (row.n >= 6 && row.n <= 49) expect({ id: row.id, device: guide.device, offline: guide.offline }).toEqual({ id: row.id, device: 'phone', offline: true });
      else if (row.n <= 5) expect({ id: row.id, offline: guide.offline }).toEqual({ id: row.id, offline: undefined });
    }
  });

  it('holds the role paths in path order', () => {
    expect(paths).toEqual(PATHS);
  });

  it('lists every desktop guide in the path of each role it holds, and no guide of another role (Task 19, E15)', () => {
    for (const role of ['engineer', 'storekeeper', 'admin'] as const) {
      const path = PATHS[role];
      const help2 = CATALOGUE.filter((r) => r.n >= 50 && r.roles.includes(role)).map((r) => r.id);
      expect({ role, missing: help2.filter((id) => !path.includes(id)) }).toEqual({ role, missing: [] });
      const strangers = path.filter((id) => !/^(start|help|tech)-/.test(id) && !guides.get(id)?.guide.roles.includes(role));
      expect({ role, strangers }).toEqual({ role, strangers: [] });
      expect({ role, repeats: path.filter((id, i) => path.indexOf(id) !== i) }).toEqual({ role, repeats: [] });
    }
    expect(PATHS.technician).toHaveLength(44);
    expect(PATHS.technician[0]).toBe('start-technician');
    expect(PATHS.technician.every((id) => id.startsWith('start-') || id.startsWith('tech-'))).toBe(true);
  });

  it('gives every module at least one guide (Task 19)', () => {
    const used = new Set([...guides.values()].map((g) => g.guide.module));
    expect(moduleList.map((m) => m.key).filter((key) => !used.has(key))).toEqual([]);
  });

  it('lists the 25 modules: the menu\'s in menu order, then the extras, each with a menu icon', () => {
    expect(moduleList.map((m) => m.key)).toEqual([...MENU_MODULES.map((m) => m.key), ...EXTRA_MODULES]);
    expect(moduleList).toHaveLength(25);
    for (const m of moduleList) expect({ key: m.key, icon: Object.prototype.hasOwnProperty.call(MODULE_ICONS, m.icon) }).toEqual({ key: m.key, icon: true });
  });

  // Every guide's module is in modules.json: the guard's (guard.ts checkLinks, help.test.ts), the one owner of the links across files.
});

/**
 * §9: What's new for the four releases the help reaches back to. Each later release adds its own file, so this list is a floor, not the
 * whole set; the newest file, compared as a version, is what the app compares (D29).
 */
const WHATS_NEW_SINCE = ['0.40.0', '0.41.0', '0.42.0', '0.43.0', '0.45.0', '0.46.0'];

/** Below zero when a is the older version: 0.10.0 is newer than 0.9.0, which text order gets wrong. */
const compareVersions = (a: string, b: string): number => {
  const [x, y] = [a, b].map((v) => v.split('.').map(Number));
  for (let i = 0; i < 3; i++) if (x[i] !== y[i]) return x[i] - y[i];
  return 0;
};

describe('What\'s new (§9)', () => {
  const { sources } = readHelpSources(fileURLToPath(new URL('.', import.meta.url)));

  it('has a What\'s new file for 0.40.0, 0.41.0, 0.42.0, 0.43.0, 0.45.0 and 0.46.0, among any later ones', () => {
    expect(sources.whatsNew.map((w) => w.name)).toEqual(expect.arrayContaining(WHATS_NEW_SINCE.map((v) => `${v}.json`)));
  });

  it('names each What\'s new file after the version it holds', () => {
    for (const w of sources.whatsNew) expect(w.name).toBe(`${w.json.version}.json`);
  });

  it('gives the highest version, compared as a version and not as text, as the newest', () => {
    expect(compareVersions('0.10.0', '0.9.0')).toBeGreaterThan(0);
    expect(compareVersions('0.46.0', '0.46.0')).toBe(0);
    const sorted = sources.whatsNew.map((w) => w.json.version).sort(compareVersions);
    expect(sorted.length).toBeGreaterThanOrEqual(WHATS_NEW_SINCE.length);
    expect(metaModule(sources)).toBe(`export const latest = '${sorted[sorted.length - 1]}';\n`);
    // The newest is never older than the newest file the floor names: 0.46.0 now, above main's 0.45.0.
    expect(compareVersions(sorted[sorted.length - 1], WHATS_NEW_SINCE[WHATS_NEW_SINCE.length - 1])).toBeGreaterThanOrEqual(0);
  });
});
