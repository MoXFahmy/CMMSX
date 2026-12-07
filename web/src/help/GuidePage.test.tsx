import i18n from '@/i18n';
import { describe, expect, it, vi } from 'vitest';
import { LazyFailedInline } from '@/components/LazyBoundary';
import { renderHtml } from '@/test/render';
import { GuideArticle, OtherLanguagePending } from './GuidePage';
import type { Guide } from './types';
import enWords from './words/en.json';
import { registerHelpWords } from './registerWords';

// B1: the help words load with help; the loader registers them before the drawer or a page renders, and here the test does.
registerHelpWords(i18n, 'en', enWords);

const guide = (over: Partial<Guide>): Guide => ({
  id: 'wo-complete-job', kind: 'task', device: 'desktop', module: 'work-orders', roles: ['technician', 'engineer'], since: '0.43.0',
  routes: ['/work-orders/:id'], permissions: [], title: 'Complete a work order', summary: 'Finish the job and record what was done.', keywords: [],
  other: { title: 'إكمال أمر عمل', keywords: [] }, steps: [{ text: 'Open the work order.', shot: null }], related: [], ...over,
});
/** The default Requester role (TenantProvisioning.cs:23). */
const REQUESTER = ['requests.create', 'locations.view', 'assets.view'];
const MANAGER = ['workorders.view', 'workorders.edit', 'workorders.execute', 'workorders.close'];
const noop = () => {};
const page = (g: Guide, perms: string[] | null, related: Guide[] = []) => renderHtml(
  <GuideArticle guide={g} lang="en" related={related} perms={perms} here={`/help/${g.id}`} onDoItNow={noop} onReadOther={noop} />,
);
/** The Do it now button's opening tag. */
const doItNow = (html: string) => html.match(/<button[^>]*data-help="help\.do-it-now"[^>]*>/)?.[0] ?? '';

describe('a guide page (test 19)', () => {
  it('disables Do it now and says why for a role without the permission', () => {
    const html = page(guide({ permissions: ['workorders.execute'], routes: ['/work-orders'] }), REQUESTER);
    expect(doItNow(html)).toContain('disabled');
    expect(html).toContain('Your role cannot do this. Ask your administrator.');
  });

  it('names the missing permission as Settings › Roles does, not by its code', () => {
    const html = page(guide({ permissions: ['workorders.execute'] }), REQUESTER);
    expect(html).toContain('Needs: Start work, log labour, tick tasks, complete work');
    expect(html).not.toContain('Needs: workorders.execute');
    expect(page(guide({ permissions: ['workorders.execute'] }), MANAGER)).not.toContain('Needs:');
  });

  it('says to open a phone guide on the phone, in place of Do it now', () => {
    const html = page(guide({ device: 'phone', routes: ['/tech'] }), MANAGER);
    expect(html).toContain('Open this on your phone');
    expect(doItNow(html)).toBe('');
  });

  it('sends a record guide to its list with a hint', () => {
    const html = page(guide({ routes: ['/work-orders/:id'] }), MANAGER);
    expect(doItNow(html)).not.toContain('disabled');
    expect(html).toContain('Open a work order first');
  });

  it('shows a step\'s HTML as text', () => {
    const html = page(guide({ steps: [{ text: 'Press <b>Save</b> and **Close**.', shot: null }] }), MANAGER);
    expect(html).toContain('&lt;b&gt;Save&lt;/b&gt;');
    expect(html).not.toContain('<b>Save</b>');
    expect(html).toContain('<strong>Close</strong>');
  });

  it('shows a grey box for a missing picture (in the full app\'s words), and nothing for a step without one', () => {
    const shot = { url: null, w: 720, h: 1560, scale: 2, boxes: {} };
    const html = page(guide({ steps: [{ text: 'Look at the list.', shot }, { text: 'Use your fingerprint.', shot: null, noShot: 'The system prompt cannot be captured' }] }), MANAGER);
    expect(html.split('Picture not available').length - 1).toBe(1);
    expect(html).not.toContain('Picture not on this phone yet');
    expect(html).not.toContain('<img');
  });

  it('shows the device, the roles, the other language\'s link, the steps\' notes and the related guides', () => {
    const related = guide({ id: 'wo-close-job', title: 'Close a work order' });
    const html = page(guide({ steps: [{ text: 'Check the parts.', shot: null, note: 'warning' }], related: ['wo-close-job'] }), MANAGER, [related]);
    expect(html).toContain('Computer');
    expect(html).toContain('Technician');
    expect(html).toContain('Engineer / planner');
    expect(html).toContain('data-help="help.read-other"');
    expect(html).toContain('Read in العربية');
    expect(html).toContain('Warning');
    expect(html).toContain('Related guides');
    expect(html).toContain('href="/help/wo-close-job"');
  });
});

describe('reading a guide in the other language (fix round 1)', () => {
  it('shows the failure with Close when the other language cannot load, and Close goes back to the page\'s own language', () => {
    const onBack = vi.fn();
    const html = renderHtml(<OtherLanguagePending failed onBack={onBack} />);
    expect(html).toContain('Help could not load. Check the connection and try again.');
    expect(html).toMatch(/<button[^>]*>[\s\S]*?Close[\s\S]*?<\/button>/);
    expect(html).not.toContain('mantine-Loader');
    // The page passes () => setOther(false) as onBack; Close on the message calls exactly that.
    const element = OtherLanguagePending({ failed: true, onBack });
    expect(element.type).toBe(LazyFailedInline);
    expect(element.props).toEqual({ message: 'help.loadFailed', onClose: onBack });
  });

  it('shows a loader while the other language loads', () => {
    const html = renderHtml(<OtherLanguagePending failed={false} onBack={noop} />);
    expect(html).toContain('mantine-Loader');
    expect(html).not.toContain('Help could not load');
  });
});
