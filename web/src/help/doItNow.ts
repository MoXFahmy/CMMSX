import { generatePath, matchPath } from 'react-router';
import type { Guide } from './types';

/**
 * D30: where Do it now goes for a record route when no record is open (the part of the route before its first parameter), with the hint
 * shown beside the button. A prefix not listed goes to itself with "Open the record first". Help 1's entries, then Help 2's desktop record
 * routes (E18).
 */
export const RECORD_HINTS: Record<string, { to: string; hint: string }> = {
  '/tech/jobs': { to: '/tech', hint: 'help.hint.job' },
  '/tech/place': { to: '/tech/scan', hint: 'help.hint.place' },
  '/tech/parts': { to: '/tech/stock', hint: 'help.hint.part' },
  '/tech/counts': { to: '/tech/stock', hint: 'help.hint.count' },
  '/tech/nameplate': { to: '/tech/scan', hint: 'help.hint.asset' },
  '/tech/nameplate-reading': { to: '/tech/scan', hint: 'help.hint.asset' },
  '/work-orders': { to: '/work-orders', hint: 'help.hint.workOrder' },
  '/assets': { to: '/assets', hint: 'help.hint.assetList' },
  '/failure-modes': { to: '/failure-modes', hint: 'help.hint.category' },
  '/work-groups': { to: '/work-groups', hint: 'help.hint.workGroup' },
  '/permits': { to: '/permits', hint: 'help.hint.permit' },
  '/pm/schedules': { to: '/pm/schedules', hint: 'help.hint.pmSchedule' },
  '/pm/templates': { to: '/pm/tasks', hint: 'help.hint.template' },
  '/inventory/parts': { to: '/inventory/parts', hint: 'help.hint.partList' },
  '/inventory/stock-changes': { to: '/inventory/stock-levels', hint: 'help.hint.stockChange' },
  '/purchasing/orders': { to: '/purchasing/orders', hint: 'help.hint.order' },
  '/purchasing/requests': { to: '/purchasing/requests', hint: 'help.hint.purchaseRequest' },
  '/contracts': { to: '/contracts', hint: 'help.hint.contract' },
  '/dashboards': { to: '/dashboards', hint: 'help.hint.dashboard' },
  '/reports': { to: '/reports', hint: 'help.hint.report' },
  '/settings/security/access-reviews': { to: '/settings/security', hint: 'help.hint.accessReview' },
};

export type DoItNow =
  | { kind: 'phone' } | { kind: 'blocked' } | { kind: 'none' }
  | { kind: 'go'; to: string } | { kind: 'list'; to: string; hint: string };

const isParam = (segment: string) => segment.startsWith(':');

/**
 * What Do it now does (spec §5, D24, D30, D36):
 * - `phone`: a phone guide on the desktop (/tech leaves the desktop frame), so the page says to open it on the phone;
 * - `none` also for a desktop guide read on the phone (Task 5): its screens are the full app's, which the technician view cannot open;
 * - `blocked`: the role lacks one of the guide's permissions (unknown permissions, `null`, on the phone offline, count as allowed);
 * - `go`: the target (`doItNow`, else the first route) has no parameters, or the current screen matches one of the guide's routes and gives them;
 * - `list`: a record route with no record open goes to its list, with a hint (RECORD_HINTS);
 * - `none`: the guide names no screen (the sign-in guide).
 */
export function doItNowTarget(guide: Pick<Guide, 'device' | 'routes' | 'doItNow' | 'permissions'>, here: string, perms: string[] | null, device: 'desktop' | 'phone'): DoItNow {
  if (guide.device === 'phone' && device === 'desktop') return { kind: 'phone' };
  if (guide.device === 'desktop' && device === 'phone') return { kind: 'none' };
  if (perms !== null && guide.permissions.some((p) => !perms.includes(p))) return { kind: 'blocked' };
  const target = guide.doItNow ?? guide.routes[0];
  if (!target) return { kind: 'none' };
  const segments = target.split('/');
  const params = segments.filter(isParam).map((s) => s.slice(1).replace(/\?$/, ''));
  if (params.length === 0) return { kind: 'go', to: target };
  for (const route of new Set([target, ...guide.routes])) {
    const m = matchPath(route, here);
    if (m && params.every((p) => m.params[p] !== undefined && m.params[p] !== '')) return { kind: 'go', to: generatePath(target, m.params as Record<string, string>) };
  }
  const prefix = segments.slice(0, segments.findIndex(isParam)).join('/') || '/';
  return { kind: 'list', ...(RECORD_HINTS[prefix] ?? { to: prefix, hint: 'help.hint.record' }) };
}
