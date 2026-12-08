import i18n from '@/i18n';
import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { DRAWER_DIALOG, SEARCH_FIELD } from './drawerPanel';
import { drawerProps, HelpDrawerBody, HelpDrawerView } from './HelpDrawer';
import { HELP_DRAWER } from './shell/panel';
import type { Guide, HelpContent, Kind } from './types';
import enWords from './words/en.json';
import { registerHelpWords } from './registerWords';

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
    guide('wo-create', 'Create a work order', ['/work-orders/new']),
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

  it('drops a pinned record guide on a more specific screen: no /work-orders/:id guide on /work-orders/new', () => {
    const html = body('/work-orders/new', 'wo-detail-read');
    expect(html).toContain('Create a work order');
    expect(html).not.toContain('Read a work order');
    // On the record itself it is kept on top.
    expect(body('/work-orders/WO-5', 'wo-detail-read')).toContain('Read a work order');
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

describe('the drawer around the body (fix round 1)', () => {
  const view = (over: Partial<Parameters<typeof HelpDrawerView>[0]> = {}) => renderHtml(
    <HelpDrawerView opened onClose={noop} isPhone={false} failed={false} onFailedClose={noop} inPlace {...over} />,
  );

  it('sits on the right in both languages: Mantine places it with flexbox, which follows dir="rtl", so right is the end side', () => {
    expect(drawerProps(false).position).toBe('right');
    expect(drawerProps(true).position).toBe('right');
  });

  it('leaves the page usable on a desktop (no overlay, no focus trap, no scroll lock, clicks reach the page), and covers a phone-sized window', () => {
    expect(drawerProps(false)).toEqual({
      position: 'right', size: 420, withOverlay: false, trapFocus: false, lockScroll: false, closeOnClickOutside: false, closeOnEscape: false,
    });
    expect(drawerProps(true)).toEqual({ position: 'right', size: '100%' });
    expect(view()).not.toContain('mantine-Drawer-overlay');
    expect(view({ isPhone: true })).toContain('mantine-Drawer-overlay');
  });

  it('leaves Esc to its own listener beside the page (drawerPanel.ts) and to Mantine on a phone-sized window (fix rounds 2 and 4)', () => {
    expect(drawerProps(false).closeOnEscape).toBe(false);
    expect(drawerProps(true)).not.toHaveProperty('closeOnEscape');
  });

  it('marks its root, around its dialog, so focus inside it can be told from focus on the page', () => {
    expect(HELP_DRAWER).toBe('[data-help-drawer]');
    const html = view();
    expect(html).toMatch(/<div[^>]*data-help-drawer="true"/);
    expect(html.indexOf('data-help-drawer')).toBeLessThan(html.indexOf('role="dialog"'));
  });

  it('has the two places focus moves to when it opens beside the page: the search field on This screen, else its dialog (fix round 4)', () => {
    // FocusOnOpen finds them by these selectors (drawerPanel.test.ts has the choice between them).
    expect(body('/settings/users')).toMatch(/<input[^>]*data-help="help\.search"/);
    expect(SEARCH_FIELD).toBe('input[data-help="help.search"]');
    expect(view()).toMatch(/<section[^>]*role="dialog"[^>]*tabindex="-1"|<section[^>]*tabindex="-1"[^>]*role="dialog"/);
    expect(DRAWER_DIALOG).toBe('section[role=dialog]');
  });

  it('titles itself with the shell word and shows a loader until the content is there', () => {
    const html = view();
    expect(html).toContain('Help and guides');
    expect(html).toContain('mantine-Loader');
    expect(html).not.toContain('Help could not load');
  });

  it('shows the failure with Close in place of the loader, and the body once there is content', () => {
    const failed = view({ failed: true });
    expect(failed).toContain('Help could not load. Check the connection and try again.');
    expect(failed).toMatch(/<button[^>]*>[\s\S]*?Close[\s\S]*?<\/button>/);
    expect(failed).not.toContain('mantine-Loader');
    const loaded = view({ children: <p>The body</p> });
    expect(loaded).toContain('<p>The body</p>');
    expect(loaded).not.toContain('mantine-Loader');
  });
});
