import i18n from '@/i18n';
import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { HelpDrawerBody } from './HelpDrawer';
import type { Guide, HelpContent, Kind } from './types';
import enWords from './words/en.json';
import { registerHelpWords } from './words';

// B1: the help words load with help; the loader registers them before the drawer or a page renders, and here the test does.
registerHelpWords(i18n, 'en', enWords);

const guide = (id: string, title: string, routes: string[], kind: Kind = 'task'): Guide => ({
  id, kind, device: routes.some((r) => r.startsWith('/tech')) ? 'phone' : 'desktop', module: 'work-orders', roles: ['technician'], since: '0.43.0', routes,
  permissions: [], title, summary: `About ${title}.`, keywords: [], other: { title, keywords: [] }, steps: [{ text: 'Press **Save**.', shot: null }], related: [],
});
const CONTENT: HelpContent = {
  lang: 'en',
  guides: [
    guide('tech-job-about', 'Your job screen', ['/tech/jobs/:id'], 'learn'),
    guide('tech-job-hold', 'Put a job on hold', ['/tech/jobs/:id']),
    guide('tech-home-list', 'Your list of jobs', ['/tech']),
    guide('admin-users-add', 'Add a user', ['/settings/users']),
    guide('admin-roles-edit', 'Change a role', ['/settings/roles']),
    guide('wo-detail-read', 'Read a work order', ['/work-orders/:id']),
  ],
  modules: [], paths: { technician: [], engineer: ['wo-detail-read'], storekeeper: [], admin: ['admin-users-add'] }, synonyms: [], whatsNew: [],
};
/** The default Maintenance Manager role: everything but users.manage and settings.manage. */
const MANAGER = ['workorders.view', 'workorders.edit', 'workorders.execute', 'inventory.view', 'inventory.transact', 'assets.view'];
const noop = () => {};
const body = (pathname: string, pinned: string | null = null, guideId: string | null = null) => renderHtml(
  <HelpDrawerBody content={CONTENT} pathname={pathname} pinned={pinned} guideId={guideId} perms={MANAGER} onOpenGuide={noop} onClose={noop} />,
);
const at = (html: string, text: string) => html.indexOf(text);

describe('the help drawer (test 17)', () => {
  it('lists the job guides under This screen on a job, the learn guide first', () => {
    const html = body('/tech/jobs/7');
    expect(html).toContain('This screen');
    expect(html).toContain('Your job screen');
    expect(html).toContain('Put a job on hold');
    expect(at(html, 'Your job screen')).toBeLessThan(at(html, 'Put a job on hold'));
    expect(at(html, 'This screen')).toBeLessThan(at(html, 'Your job screen'));
    expect(html).not.toContain('Your list of jobs');
    expect(html).not.toContain('No guide for this screen yet.');
  });

  it('shows only the users guide on Settings › Users', () => {
    const html = body('/settings/users');
    expect(html).toContain('Add a user');
    expect(html).not.toContain('Change a role');
    expect(html).not.toContain('Read a work order');
  });

  it('says there is no guide yet, with the search and the start card of the user\'s path', () => {
    const html = body('/inventory');
    expect(html).toContain('No guide for this screen yet.');
    expect(html).toContain('data-help="help.search"');
    expect(html).toContain('Engineer / planner');
    expect(html).not.toContain('Store keeper');
  });

  it('keeps the last guide pinned on top while its route matches', () => {
    const html = body('/tech/jobs/7', 'tech-job-hold');
    expect(at(html, 'Put a job on hold')).toBeGreaterThan(-1);
    expect(at(html, 'Put a job on hold')).toBeLessThan(at(html, 'Your job screen'));
    expect(html.split('Put a job on hold').length - 1).toBe(1);
    const away = body('/tech/sync', 'tech-job-hold');
    expect(away).not.toContain('Put a job on hold');
    expect(away).toContain('No guide for this screen yet.');
  });

  it('shows a guide opened in the drawer with its steps and Open full page', () => {
    const html = body('/tech/jobs/7', 'tech-job-hold', 'tech-job-hold');
    expect(html).toContain('Put a job on hold');
    expect(html).toContain('<strong>Save</strong>');
    expect(html).toContain('Open full page');
    expect(html).toContain('href="/help/tech-job-hold"');
  });

  it('holds its content in the drawer crop and names its parts for the pictures', () => {
    const html = body('/tech/jobs/7');
    expect(html).toContain('data-help-crop="drawer"');
    expect(html).toContain('data-help="help.drawer.this-screen"');
    expect(html).toContain('data-help="help.drawer.all"');
    expect(html).toContain('href="/help"');
  });
});
