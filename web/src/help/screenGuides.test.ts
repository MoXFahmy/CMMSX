import { describe, expect, it } from 'vitest';
import { guidesForPath, routeMatches } from './screenGuides';
import type { Guide, Kind } from './types';

const guide = (id: string, routes: string[], kind: Kind = 'task'): Guide => ({
  id, kind, device: 'desktop', module: 'work-orders', roles: ['engineer'], since: '0.43.0', routes, permissions: [],
  title: id, summary: 'A summary.', keywords: [], other: { title: id, keywords: [] }, steps: [{ text: 'Open it.', shot: null }], related: [],
});

const GUIDES: Guide[] = [
  guide('wo-detail', ['/work-orders/:id']),
  guide('wo-close', ['/work-orders/:id']),
  guide('wo-new', ['/work-orders/new']),
  guide('wo-list', ['/work-orders']),
  guide('settings-users', ['/settings/users']),
  guide('settings-roles', ['/settings/roles']),
  guide('tech-home', ['/tech']),
  guide('tech-job-hold', ['/tech/jobs/:id']),
  guide('tech-job-about', ['/tech/jobs/:id'], 'learn'),
  guide('tech-job-finish', ['/tech/jobs/:id']),
  guide('start-help', ['/help/:id'], 'start'),
  guide('help-new', ['/help/new']),
  guide('tech-sign-in', []),
];
const ids = (pathname: string) => guidesForPath(GUIDES, pathname).map((g) => g.id);

describe('"This screen" (D25, Review Focus 2)', () => {
  it('keeps only the guides of the most specific route', () => {
    expect(ids('/work-orders/new')).toEqual(['wo-new']);
    expect(ids('/work-orders/WO-5')).toEqual(['wo-close', 'wo-detail']);
    expect(ids('/work-orders')).toEqual(['wo-list']);
    expect(ids('/settings/users')).toEqual(['settings-users']);
    expect(ids('/help/new')).toEqual(['help-new']);
    expect(ids('/help/tech-job-hold')).toEqual(['start-help']);
  });

  it('puts the learn guide first, then tasks, then start guides, each by id', () => {
    expect(ids('/tech/jobs/12')).toEqual(['tech-job-about', 'tech-job-finish', 'tech-job-hold']);
    const mixed = [guide('b-start', ['/x'], 'start'), guide('z-task', ['/x']), guide('a-task', ['/x']), guide('m-learn', ['/x'], 'learn')];
    expect(guidesForPath(mixed, '/x').map((g) => g.id)).toEqual(['m-learn', 'a-task', 'z-task', 'b-start']);
  });

  it('never shows a shorter route\'s guides on a longer one, or the other way round', () => {
    expect(ids('/tech/jobs/12')).not.toContain('tech-home');
    expect(ids('/tech')).toEqual(['tech-home']);
  });

  it('gives nothing for a screen no guide names, or with no guides', () => {
    expect(ids('/nowhere')).toEqual([]);
    expect(guidesForPath([], '/work-orders')).toEqual([]);
  });

  it('keeps a pinned guide while one of its routes matches', () => {
    const pinned = GUIDES.find((g) => g.id === 'tech-job-hold')!;
    expect(routeMatches(pinned, '/tech/jobs/3')).toBe(true);
    expect(routeMatches(pinned, '/tech')).toBe(false);
    expect(routeMatches(pinned, '/tech/jobs/3/parts')).toBe(false);
    expect(routeMatches(GUIDES.find((g) => g.id === 'tech-sign-in')!, '/tech')).toBe(false);
  });
});
