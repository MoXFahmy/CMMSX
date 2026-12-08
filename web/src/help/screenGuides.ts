import { matchRoutes } from 'react-router';
import type { Guide, Kind } from './types';

const KIND_ORDER: Record<Kind, number> = { learn: 0, task: 1, start: 2 };
/** Guides by id: the order of every list of guides that has no other order. */
export const byId = (a: Pick<Guide, 'id'>, b: Pick<Guide, 'id'>): number => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0);
const byKindThenId = (a: Guide, b: Guide): number => KIND_ORDER[a.kind] - KIND_ORDER[b.kind] || byId(a, b);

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

/**
 * The drawer's guides for a screen: the pinned guide (the last one opened) on top while it is one of the screen's guides, then the others.
 * A pinned guide whose route matches but ranks below a more specific one (a /work-orders/:id guide on /work-orders/new) is not shown.
 */
export function drawerGuides(guides: Guide[], pathname: string, pinned: string | null): { pin?: Guide; here: Guide[] } {
  const all = guidesForPath(guides, pathname);
  const pin = pinned ? all.find((g) => g.id === pinned) : undefined;
  return { pin, here: all.filter((g) => g !== pin) };
}
