import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { readHelpSources, toContent } from '../build/helpContent';
import { byId, drawerGuides, guidesForPath } from './screenGuides';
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

  it('keeps a pinned guide on top while it is one of the screen\'s guides', () => {
    const drawer = (pathname: string, pinned: string | null) => {
      const { pin, here } = drawerGuides(GUIDES, pathname, pinned);
      return { pin: pin?.id, here: here.map((g) => g.id) };
    };
    expect(drawer('/tech/jobs/3', 'tech-job-hold')).toEqual({ pin: 'tech-job-hold', here: ['tech-job-about', 'tech-job-finish'] });
    expect(drawer('/work-orders/WO-5', 'wo-detail')).toEqual({ pin: 'wo-detail', here: ['wo-close'] });
    expect(drawer('/tech', 'tech-job-hold')).toEqual({ pin: undefined, here: ['tech-home'] });
    expect(drawer('/tech/jobs/3/parts', 'tech-job-hold')).toEqual({ pin: undefined, here: [] });
    expect(drawer('/tech', 'tech-sign-in')).toEqual({ pin: undefined, here: ['tech-home'] });
    expect(drawer('/tech/jobs/3', null)).toEqual({ pin: undefined, here: ['tech-job-about', 'tech-job-finish', 'tech-job-hold'] });
  });

  it('drops a pinned guide of a less specific route: a /work-orders/:id guide is not kept on /work-orders/new', () => {
    // matchPath alone would keep it (":id" matches "new"); the route ranking does not.
    const { pin, here } = drawerGuides(GUIDES, '/work-orders/new', 'wo-detail');
    expect(pin).toBeUndefined();
    expect(here.map((g) => g.id)).toEqual(['wo-new']);
  });

  it('orders guides by id with one comparator', () => {
    expect([{ id: 'b' }, { id: 'c' }, { id: 'a' }, { id: 'b' }].sort(byId).map((g) => g.id)).toEqual(['a', 'b', 'b', 'c']);
  });
});

describe('This screen over the real guides', () => {
  const real = toContent(readHelpSources(fileURLToPath(new URL('.', import.meta.url))).sources, 'en').guides;
  const realIds = (pathname: string) => guidesForPath(real, pathname).map((g) => g.id);

  it.each([
    ['/work-orders/new', '/work-orders/123', 'wo-tasks'],
    ['/inventory/parts/new', '/inventory/parts/123', 'inv-receive'],
    ['/pm/schedules/new', '/pm/schedules/123', 'pm-overview'],
  ])('keeps %s apart from %s', (newPath, idPath, witness) => {
    expect(guidesForPath(real, newPath).length, `the guides on ${newPath}`).toBeGreaterThan(0);
    for (const g of guidesForPath(real, newPath)) expect(g.routes, `${g.id} on ${newPath}`).toContain(newPath);
    expect(realIds(idPath)).toContain(witness);
    expect(realIds(newPath)).not.toContain(witness);
  });

  it('shows the named guides on their screens', () => {
    expect(realIds('/settings/organization')).toContain('adm-organization');
    expect(realIds('/settings/devices')).toContain('adm-security');
    expect(realIds('/')).toEqual(expect.arrayContaining(['home-overview', 'acct-language']));
    expect(realIds('/map')).toEqual(expect.arrayContaining(['map-view', 'plan-map']));
  });

  it('shows each desktop guide on each of its own routes', () => {
    const missed: string[] = [];
    const desktop = real.filter((x) => x.device === 'desktop');
    expect(desktop.length).toBeGreaterThanOrEqual(120);
    for (const g of desktop) {
      for (const route of g.routes) {
        const path = route.replace(/:[^/]+/g, '123');
        if (!realIds(path).includes(g.id)) missed.push(`${g.id} on ${route}`);
      }
    }
    expect(missed).toEqual([]);
  });
});
