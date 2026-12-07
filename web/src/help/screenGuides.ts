import { matchPath, matchRoutes } from 'react-router';
import type { Guide, Kind } from './types';

const KIND_ORDER: Record<Kind, number> = { learn: 0, task: 1, start: 2 };
const byKindThenId = (a: Guide, b: Guide): number => KIND_ORDER[a.kind] - KIND_ORDER[b.kind] || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0);

/**
 * D25 (Review Focus 2): the guides for a screen. react-router ranks every guide route pattern against the path as the app's own routes are
 * ranked, and only the guides of the best match are kept, so /work-orders/new never shows the /work-orders/:id guides. Learn guides first,
 * then tasks, then start guides, each by id.
 */
export function guidesForPath(guides: Guide[], pathname: string): Guide[] {
  const patterns = [...new Set(guides.flatMap((g) => g.routes))];
  if (patterns.length === 0) return [];
  const best = matchRoutes(patterns.map((path) => ({ path })), pathname)?.at(-1)?.route.path;
  if (!best) return [];
  return guides.filter((g) => g.routes.includes(best)).sort(byKindThenId);
}

/** True while one of the guide's routes matches the path (the pinned guide stays on top of the drawer only then). */
export function routeMatches(guide: Pick<Guide, 'routes'>, pathname: string): boolean {
  return guide.routes.some((r) => matchPath(r, pathname) !== null);
}
