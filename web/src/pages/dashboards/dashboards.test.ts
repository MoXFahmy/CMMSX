import { describe, expect, it } from 'vitest';
import { CARD_INFO, HOME_CARD_TYPES } from '@/pages/home/cards';
import { MENU_MODULES } from '@/components/menuModules';
import {
  isSecureUrl, MAX_WIDGETS, moveWidget, newWidget, problemOf, queryParam, queueRequest, reportLink, toInput, validateWidget, visibleWidgets, WIDGET_TYPES, withQueryParam, type WidgetView,
} from './dashboards';

const w = (id: string, patch: Partial<WidgetView> = {}): WidgetView => ({ id, type: 'bulletin', width: 'half', available: true, ...patch });
const ids = (list: WidgetView[]) => list.map((x) => x.id);

describe('moveWidget', () => {
  const list = [w('a'), w('b'), w('c')];
  it('moves a widget up and down', () => {
    expect(ids(moveWidget(list, 1, -1))).toEqual(['b', 'a', 'c']);
    expect(ids(moveWidget(list, 1, 1))).toEqual(['a', 'c', 'b']);
  });
  it('leaves the list alone at either end or for a place that is not there', () => {
    expect(moveWidget(list, 0, -1)).toBe(list);
    expect(moveWidget(list, 2, 1)).toBe(list);
    expect(moveWidget(list, 7, -1)).toBe(list);
    expect(moveWidget([], 0, 1)).toEqual([]);
  });
  it('does not change the list it was given', () => {
    moveWidget(list, 0, 1);
    expect(ids(list)).toEqual(['a', 'b', 'c']);
  });
});

describe('newWidget', () => {
  it('knows the seven kinds, as the server does', () => {
    expect([...WIDGET_TYPES]).toEqual(['card', 'report', 'saved-report', 'kpi-trend', 'queue', 'link', 'bulletin']);
  });
  it('starts each kind with its own defaults', () => {
    expect(newWidget('card')).toMatchObject({ type: 'card', width: 'half', cardType: null, available: true });
    expect(newWidget('report')).toMatchObject({ type: 'report', width: 'full', reportKey: null, view: 'table', choices: { preset: 'last12' } });
    expect(newWidget('saved-report')).toMatchObject({ type: 'saved-report', width: 'half', savedReportId: null, view: 'table' });
    expect(newWidget('kpi-trend')).toMatchObject({ type: 'kpi-trend', width: 'full', kpiKeys: ['wo-raised', 'wo-completed'], months: 12, siteId: null });
    expect(newWidget('queue')).toMatchObject({ type: 'queue', width: 'half', query: '' });
    expect(newWidget('link')).toMatchObject({ type: 'link', width: 'half', label: '', url: 'https://' });
    expect(newWidget('bulletin')).toMatchObject({ type: 'bulletin', width: 'half' });
  });
  it('gives each a short id that is not one already on the board', () => {
    const taken = ['a1b2c3d4'];
    const made = Array.from({ length: 30 }, () => newWidget('link', taken).id);
    expect(new Set(made).size).toBe(30);
    expect(made.every((id) => /^[A-Za-z0-9_-]{1,40}$/.test(id) && !taken.includes(id))).toBe(true);
  });
});

describe('validateWidget', () => {
  it('asks for a card, a report and a saved report', () => {
    expect(validateWidget(newWidget('card'))).toBe('dashboards.err.card');
    expect(validateWidget({ ...newWidget('card'), cardType: 'late-work' })).toBeNull();
    expect(validateWidget(newWidget('report'))).toBe('dashboards.err.report');
    expect(validateWidget({ ...newWidget('report'), reportKey: 'wo-throughput' })).toBeNull();
    expect(validateWidget(newWidget('saved-report'))).toBe('dashboards.err.saved');
    expect(validateWidget({ ...newWidget('saved-report'), savedReportId: 'x' })).toBeNull();
  });
  it('wants a link to be https, with a label', () => {
    const link = { ...newWidget('link'), label: 'Plant BI' };
    expect(validateWidget({ ...link, url: 'https://' })).toBe('dashboards.err.https');
    expect(validateWidget({ ...link, url: 'http://bi.example.com' })).toBe('dashboards.err.https');
    expect(validateWidget({ ...link, url: 'javascript:alert(1)' })).toBe('dashboards.err.https');
    expect(validateWidget({ ...link, url: 'https://user:pw@bi.example.com' })).toBe('dashboards.err.https');
    expect(validateWidget({ ...link, url: 'https://bi.example.com/a b' })).toBe('dashboards.err.https');
    expect(validateWidget({ ...link, url: `https://bi.example.com/${'a'.repeat(500)}` })).toBe('dashboards.err.https');
    expect(validateWidget({ ...link, url: 'https://bi.example.com/plant' })).toBeNull();
    expect(validateWidget({ ...link, label: ' ', url: 'https://bi.example.com' })).toBe('dashboards.err.label');
    expect(isSecureUrl('HTTPS://bi.example.com')).toBe(true);
  });
  it('wants one to ten KPIs over three to twenty-four months', () => {
    const k = newWidget('kpi-trend');
    expect(validateWidget({ ...k, kpiKeys: [] })).toBe('dashboards.err.kpis');
    expect(validateWidget({ ...k, kpiKeys: Array.from({ length: 11 }, (_, i) => `k${i}`) })).toBe('dashboards.err.kpis');
    expect(validateWidget({ ...k, kpiKeys: Array.from({ length: 10 }, (_, i) => `k${i}`) })).toBeNull();
    expect(validateWidget({ ...k, months: 2 })).toBe('dashboards.err.months');
    expect(validateWidget({ ...k, months: 25 })).toBe('dashboards.err.months');
    expect(validateWidget({ ...k, months: 24 })).toBeNull();
    expect(validateWidget({ ...k, months: 3 })).toBeNull();
  });
  it('keeps a title to 60 characters', () => {
    expect(validateWidget({ ...newWidget('bulletin'), title: 'x'.repeat(61) })).toBe('dashboards.err.title');
    expect(validateWidget({ ...newWidget('bulletin'), title: 'x'.repeat(60) })).toBeNull();
    expect(validateWidget(newWidget('queue'))).toBeNull();
  });
});

describe('problemOf', () => {
  it('names the first widget that is not ready, by its place', () => {
    const good = { ...newWidget('link'), label: 'BI', url: 'https://bi.example.com' };
    expect(problemOf('Plant', [good, newWidget('card'), newWidget('report')])).toEqual({ key: 'dashboards.err.card', place: 2 });
    expect(problemOf('Plant', [good])).toBeNull();
  });
  it('wants a name, at most 16 widgets, and nothing the viewer cannot see', () => {
    expect(problemOf('  ', [])).toEqual({ key: 'dashboards.err.name' });
    expect(problemOf('x'.repeat(81), [])).toEqual({ key: 'dashboards.err.name' });
    expect(problemOf('Plant', Array.from({ length: MAX_WIDGETS + 1 }, (_, i) => w(`w${i}`)))).toEqual({ key: 'dashboards.err.tooMany' });
    expect(problemOf('Plant', [w('a'), w('b', { available: false })])).toEqual({ key: 'dashboards.err.blocked', place: 2 });
  });
});

describe('visibleWidgets', () => {
  it('keeps a widget the viewer cannot see where it is, in the same size, without its settings', () => {
    const list = [w('a', { type: 'link', label: 'x', url: 'https://x.example.com', title: 'A' }), w('b', { type: 'report', width: 'full', available: false, title: 'Secret', reportKey: 'costs' }), w('c')];
    const shown = visibleWidgets(list);
    expect(ids(shown)).toEqual(['a', 'b', 'c']);
    expect(shown[1]).toEqual({ id: 'b', type: 'report', width: 'full', available: false });
    expect(shown[0]).toBe(list[0]);
  });
});

describe('what is sent', () => {
  it('drops the viewer flag and keeps the settings', () => {
    const input = toInput([{ ...newWidget('link', []), id: 'l1', label: 'BI', url: 'https://bi.example.com' }]);
    expect(input[0]).not.toHaveProperty('available');
    expect(input[0]).toMatchObject({ id: 'l1', type: 'link', label: 'BI', url: 'https://bi.example.com' });
  });
  it('opens a report with its choices and columns', () => {
    expect(reportLink('wo-throughput', { preset: 'last30', siteId: 's1' }, ['a', 'b'])).toBe('/reports/wo-throughput?preset=last30&siteId=s1&cols=a%2Cb');
    expect(reportLink('costs', { from: '2026-01-01', to: '2026-02-01' }, null)).toBe('/reports/costs?from=2026-01-01&to=2026-02-01');
  });
  it('asks the work order list for ten rows, with the list\'s own query', () => {
    const can = () => true;
    const r = queueRequest('view=overdue&siteId=s1', can);
    expect(r.path).toBe('/work-orders');
    expect(r.query).toMatchObject({ overdue: 'true', siteId: 's1', page: 1, pageSize: 10, status: ['Open', 'InProgress', 'OnHold'] });
    expect(r.link).toBe('/work-orders?view=overdue&siteId=s1');
    expect(queueRequest('', can).link).toBe('/work-orders');
  });
});

describe('the dashboard on the home page and in the menu', () => {
  it('is a full-width home card kept in step with the server, just before the bulletin', () => {
    expect(HOME_CARD_TYPES).toContain('dashboard');
    expect(CARD_INFO.dashboard).toEqual({ width: 'full', group: 'tools', needs: [['dashboard.view']] });
    expect(HOME_CARD_TYPES.slice(-3)).toEqual(['dashboard', 'bulletin', 'shortcuts']);
  });
  it('has its menu module, shown with dashboard.view', () => {
    expect(MENU_MODULES.find((m) => m.key === 'dashboards')).toEqual({ key: 'dashboards', anyOf: ['dashboard.view'] });
  });
});

describe('a queue widget\'s address', () => {
  it('sets and drops one parameter at a time', () => {
    expect(withQueryParam('', 'view', 'overdue')).toBe('view=overdue');
    expect(withQueryParam('view=overdue&siteId=s1', 'siteId', null)).toBe('view=overdue');
    expect(withQueryParam('?view=overdue', 'tab', 'Open')).toBe('view=overdue&tab=Open');
    expect(withQueryParam('view=overdue', 'view', 'mine')).toBe('view=mine');
    expect(queryParam('view=overdue&siteId=s1', 'siteId')).toBe('s1');
    expect(queryParam(null, 'siteId')).toBe('');
  });
});
