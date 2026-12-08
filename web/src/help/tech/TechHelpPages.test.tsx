import { MantineProvider } from '@mantine/core';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter, Route, Routes } from 'react-router';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { renderHtml } from '@/test/render';
import { HelpDrawerBody } from '../HelpDrawer';
import { HelpPlaceContext, PHONE } from '../place';
import { registerHelpWords } from '../registerWords';
import { HelpProvider } from '../shell/HelpProvider';
import type { Guide, HelpContent } from '../types';
import { WhatsNewList } from '../WhatsNewList';
import enWords from '../words/en.json';
import TechHelpPages, { TechHelpHome } from './TechHelpPages';
import { TechHelpSheetView } from './TechHelpSheet';

// B1: the help words load with help; the loader registers them before a page renders, and here the test does.
registerHelpWords(i18n, 'en', enWords);

const shot = (url: string | null) => ({ url, w: 720, h: 1560, scale: 2, boxes: {} });
const guide = (id: string, title: string, over: Partial<Guide> = {}): Guide => ({
  id, kind: 'task', device: 'phone', module: 'tech', roles: ['technician'], since: '0.43.0', routes: ['/tech'], permissions: [],
  title, summary: `About ${title}.`, keywords: [], other: { title, keywords: [] }, steps: [{ text: 'Tap **Start**.', shot: null }], related: [], ...over,
});
const CONTENT: HelpContent = {
  lang: 'en',
  guides: [
    guide('tech-home-list', 'Your list of jobs', { kind: 'learn' }),
    guide('tech-job-start', 'Start a job', {
      offline: true, routes: ['/tech/jobs/:id'],
      steps: [{ text: 'Open the job.', shot: shot(null) }, { text: 'Tap **Start**.', shot: shot('/assets/help/tech-job-start-2-AbC1.webp') }],
    }),
    guide('tech-receive', 'Receive delivered parts', { module: 'stock', roles: ['storekeeper'], routes: ['/tech/receive'] }),
    guide('admin-users-add', 'Add a user', { device: 'desktop', module: 'settings', roles: ['admin'], routes: ['/settings/users'] }),
  ],
  modules: [
    { key: 'tech', icon: 'device-mobile', title: 'Technician app', text: 'The phone.', other: { title: 'تطبيق الفني' } },
    { key: 'stock', icon: 'package', title: 'Stock', text: 'Parts.', other: { title: 'المخزون' } },
    { key: 'settings', icon: 'settings', title: 'Settings', text: 'Set up.', other: { title: 'الإعدادات' } },
  ],
  paths: { technician: ['tech-home-list', 'tech-job-start'], engineer: [], storekeeper: ['tech-receive'], admin: ['admin-users-add'] },
  synonyms: [],
  whatsNew: [{ version: '0.43.0', date: '2026-12-07', items: [{ roles: ['technician'], title: 'Help on the phone', text: 'Tap ?.', guide: 'tech-job-start' }] }],
};
/** The default Technician role (TenantProvisioning.cs:19-22): it has inventory.transact too. */
const TECHNICIAN = ['workorders.view', 'workorders.execute', 'inventory.view', 'inventory.transact', 'meters.record'];
/** A store keeper: stock without the job permissions. */
const STOREKEEPER = ['inventory.view', 'inventory.transact'];

const home = (perms: string[] | null) => renderHtml(<HelpPlaceContext.Provider value={PHONE}><TechHelpHome content={CONTENT} perms={perms} /></HelpPlaceContext.Provider>);
/**
 * The titles of the paths on /tech/help, in order: the headings between the paths' anchor and What's new, which comes next (fix round 1:
 * never the "Technician app" module further down).
 */
const paths = (html: string) => {
  const start = html.indexOf('data-help="tech.help.paths"');
  const end = html.indexOf('What&#x27;s new in', start);
  expect(start).toBeGreaterThan(-1);
  expect(end).toBeGreaterThan(start);
  return [...html.slice(start, end).matchAll(/<h4\b[^>]*>([^<]*)<\/h4>/g)].map((m) => m[1]);
};
/** A phone help page at `path`, with the help content already loaded, inside the phone's help shell. */
const page = (path: string, which: 'home' | 'guide' | 'new') => {
  const client = new QueryClient();
  client.setQueryData(['help', 'en'], CONTENT);
  return renderToStaticMarkup(
    <MantineProvider><QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}><HelpProvider variant="phone">
      <Routes><Route path={which === 'guide' ? '/tech/help/:id' : path} element={<TechHelpPages page={which} />} /></Routes>
    </HelpProvider></MemoryRouter></QueryClientProvider></MantineProvider>,
  );
};

describe('/tech/help (Task 5, D10)', () => {
  it('shows the Technician path, then the Store keeper path, when no permissions are known (offline)', () => {
    expect(paths(home(null))).toEqual(['Technician', 'Store keeper']);
  });

  it('shows only the Technician path for the Technician role', () => {
    const html = home(TECHNICIAN);
    expect(paths(html)).toEqual(['Technician']);
    expect(html).not.toContain('Store keeper');
  });

  it('shows the Store keeper path first for a store keeper', () => {
    expect(paths(home(STOREKEEPER))).toEqual(['Store keeper', 'Technician']);
  });

  it('lists each path\'s guides in order with a read count, What\'s new and the phone guides by module, all linking under /tech/help', () => {
    const html = home(null);
    expect(html).toContain('0 of 2 read');
    expect(html.indexOf('1. Your list of jobs')).toBeLessThan(html.indexOf('2. Start a job'));
    expect(html).toContain('What&#x27;s new in 0.43.0');
    expect(html).toContain('href="/tech/help/new"');
    expect(html).toContain('Technician app');
    expect(html).toContain('Stock');
    expect(html).not.toContain('Add a user'); // a desktop guide is no phone guide (search still finds it)
    expect(html).toContain('href="/tech/help/tech-job-start"');
    expect(html).not.toMatch(/href="\/help/);
    expect(html).toContain('data-help="help.search"');
  });

  it('shows a module title written as a [[key]] label in the app\'s words (modules.json, Task 9)', () => {
    const content = { ...CONTENT, modules: CONTENT.modules.map((m) => (m.key === 'stock' ? { ...m, title: '[[nav.inventory]]' } : m)) };
    const html = renderHtml(<HelpPlaceContext.Provider value={PHONE}><TechHelpHome content={content} perms={null} /></HelpPlaceContext.Provider>);
    expect(html).toContain('>Inventory<');
    expect(html).not.toContain('[[nav.inventory]]');
  });

  it('shows a guide with its steps, a grey box for a picture not on the phone, full-width pictures and Do it now for the phone', () => {
    const html = page('/tech/help/tech-job-start', 'guide');
    expect(html).toContain('Start a job');
    expect(html).toContain('Open the job.');
    expect(html.split('Picture not on this phone yet').length - 1).toBe(1);
    expect(html).toContain('src="/assets/help/tech-job-start-2-AbC1.webp"');
    expect(html).not.toMatch(/max-width:(360px|calc\(22\.5rem)/); // neither the desktop's cap nor the picture's natural width
    expect(html).toContain('data-help="help.do-it-now"');
    expect(html).not.toContain('Open this on your phone');
    expect(html).toContain('Read in العربية');
    expect(html).toContain('href="/tech/help"'); // the way back
  });

  it('offers no Do it now for a desktop guide read on the phone', () => {
    const html = page('/tech/help/admin-users-add', 'guide');
    expect(html).toContain('Add a user');
    expect(html).not.toContain('data-help="help.do-it-now"');
  });

  it('shows What\'s new with its links under /tech/help', () => {
    const html = page('/tech/help/new', 'new');
    expect(html).toContain('What&#x27;s new in 0.43.0');
    expect(html).toContain('href="/tech/help/tech-job-start"');
  });
});

describe('the phone\'s help sheet (Task 5)', () => {
  const body = (guideId: string | null) => renderHtml(
    <HelpPlaceContext.Provider value={PHONE}>
      <HelpDrawerBody content={CONTENT} pathname="/tech/jobs/7" pinned={null} guideId={guideId} perms={null} onOpenGuide={() => {}} onClose={() => {}} unseen />
    </HelpPlaceContext.Provider>,
  );

  it('holds the drawer\'s body with its links under /tech/help', () => {
    const list = body(null);
    expect(list).toContain('Start a job'); // This screen on a job
    expect(list).toContain('href="/tech/help/new"');
    expect(list).toContain('href="/tech/help"');
    expect(list).not.toMatch(/href="\/help/);
    expect(body('tech-job-start')).toContain('href="/tech/help/tech-job-start"'); // Open full page
  });

  it('is a bottom sheet 85 % high, with the loader or the failure message before the content', () => {
    const view = (failed: boolean) => renderHtml(<TechHelpSheetView opened onClose={() => {}} failed={failed} onFailedClose={() => {}} inPlace />);
    expect(view(false)).toContain('mantine-Loader');
    expect(view(false)).toContain('Help and guides');
    expect(view(false)).toContain('data-help-drawer');
    expect(view(false)).toContain('--drawer-size:85%');
    expect(view(true)).toContain('Help could not load. Check the connection and try again.');
  });

  it('keeps What\'s new links in the full app on the desktop', () => {
    expect(renderHtml(<WhatsNewList releases={CONTENT.whatsNew} perms={null} />)).toContain('href="/help/tech-job-start"');
  });
});
