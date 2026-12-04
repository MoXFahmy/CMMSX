import { del, get, post, put } from '@/api/client';
import { apiQuery, type Can } from '@/components/list/apiQueries';
import type { PagedQuery } from '@/pages/home/listCards';
import { DEFAULT_KPIS } from '@/pages/reports/kpiTrend';
import { paramsFromChoices, type ReportChoices } from '@/pages/reports/savedReports';

/** The kinds of widget, in the order the type picker offers them (the server keeps the same seven). */
export const WIDGET_TYPES = ['card', 'report', 'saved-report', 'kpi-trend', 'queue', 'link', 'bulletin'] as const;
export type WidgetType = (typeof WIDGET_TYPES)[number];
export type WidgetWidth = 'half' | 'full';
export type ReportView = 'chart' | 'table' | 'summary';
export const REPORT_VIEWS: ReportView[] = ['chart', 'table', 'summary'];

/** The server's limits (spec C12). */
export const MAX_WIDGETS = 16, MAX_NAME = 80, MAX_TITLE = 60, MAX_URL = 500, MAX_LABEL = 60, MAX_QUEUE_ROWS = 10, MIN_MONTHS = 3, MAX_MONTHS = 24, MAX_KPI_KEYS = 10;

/**
 * A widget as the server shows it to this person: the settings of its kind only when they may see it (`available`); otherwise just its place and
 * size. The same shape is edited and sent back (without `available`).
 */
export type WidgetView = {
  id: string; type: WidgetType; title?: string | null; width: WidgetWidth; available: boolean;
  cardType?: string | null; reportKey?: string | null; choices?: ReportChoices | null; columns?: string[] | null; view?: ReportView | null;
  savedReportId?: string | null; kpiKeys?: string[] | null; months?: number | null; siteId?: string | null; query?: string | null; label?: string | null; url?: string | null;
};

export type DashboardSummary = {
  id: string; name: string; widgetCount: number; ownerUserId: string; ownerName: string | null; sharedRoleIds: string[]; mine: boolean; canEdit: boolean; canDelete: boolean;
  createdAt: string; updatedAt: string | null;
};
export type DashboardDetail = Omit<DashboardSummary, 'widgetCount'> & { widgets: WidgetView[] };
export type DashboardInput = { name: string; widgets: Omit<WidgetView, 'available'>[]; sharedRoleIds: string[] };

export const listDashboards = () => get<DashboardSummary[]>('/dashboards');
export const getDashboard = (id: string) => get<DashboardDetail>(`/dashboards/${id}`);
export const createDashboard = (input: DashboardInput) => post<{ id: string }>('/dashboards', input);
export const updateDashboard = (id: string, input: DashboardInput) => put<{ id: string }>(`/dashboards/${id}`, input);
export const deleteDashboard = (id: string) => del(`/dashboards/${id}`);
export const copyDashboard = (id: string) => post<{ id: string; dropped: number }>(`/dashboards/${id}/copy`);
/** The dashboards shared with a role (the role home editor's choices). */
export const sharedWith = (roleId: string) => get<{ id: string; name: string }[]>(`/dashboards/shared-with/${roleId}`);

/** Where each kind starts: its size and settings, with nothing chosen that the person must choose. */
export function newWidget(type: WidgetType, taken: string[] = []): WidgetView {
  const base = { id: newId(taken), type, width: 'half' as WidgetWidth, available: true };
  switch (type) {
    case 'card': return { ...base, cardType: null };
    case 'report': return { ...base, width: 'full', reportKey: null, view: 'table', choices: { preset: 'last12' }, columns: null };
    case 'saved-report': return { ...base, savedReportId: null, view: 'table' };
    case 'kpi-trend': return { ...base, width: 'full', kpiKeys: [...DEFAULT_KPIS], months: 12, siteId: null };
    case 'queue': return { ...base, query: '' };
    case 'link': return { ...base, label: '', url: 'https://' };
    case 'bulletin': return base;
  }
}

/** A short id that is not on the board yet: it only names the widget's place on the screen. */
function newId(taken: string[]): string {
  for (;;) {
    const id = Math.random().toString(36).slice(2, 10).padEnd(8, '0');
    if (!taken.includes(id)) return id;
  }
}

/** The widgets after moving one a place up (-1) or down (1); at either end, or for a place that is not there, the same list comes back. */
export function moveWidget<T>(list: T[], index: number, by: -1 | 1): T[] {
  const j = index + by;
  if (index < 0 || index >= list.length || j < 0 || j >= list.length) return list;
  const next = [...list];
  [next[index], next[j]] = [next[j], next[index]];
  return next;
}

/** An absolute https address with a host and no sign-in details, up to 500 characters, with no spaces or control characters (the server checks the same). */
export function isSecureUrl(url: string | null | undefined): boolean {
  const s = (url ?? '').trim();
  // eslint-disable-next-line no-control-regex
  if (!s || s.length > MAX_URL || /[\s\u0000-\u001f\u007f]/.test(s) || !/^https:\/\//i.test(s)) return false;
  try {
    const u = new URL(s);
    return u.protocol === 'https:' && u.hostname.length > 0 && !u.username && !u.password;
  } catch { return false; }
}

/** The words (a translation key) of what is wrong with a widget's settings, or null. A convenience: the server has the last word and its message is shown too. */
export function validateWidget(w: WidgetView): string | null {
  if ((w.title?.trim().length ?? 0) > MAX_TITLE) return 'dashboards.err.title';
  switch (w.type) {
    case 'card': return w.cardType ? null : 'dashboards.err.card';
    case 'report': return w.reportKey ? null : 'dashboards.err.report';
    case 'saved-report': return w.savedReportId ? null : 'dashboards.err.saved';
    case 'kpi-trend': {
      const n = w.kpiKeys?.length ?? 0;
      if (n < 1 || n > MAX_KPI_KEYS) return 'dashboards.err.kpis';
      const months = w.months ?? 12;
      return months < MIN_MONTHS || months > MAX_MONTHS ? 'dashboards.err.months' : null;
    }
    case 'link': {
      const label = w.label?.trim() ?? '';
      if (!label || label.length > MAX_LABEL) return 'dashboards.err.label';
      return isSecureUrl(w.url) ? null : 'dashboards.err.https';
    }
    default: return null;
  }
}

/** What stops a dashboard being saved: its name, too many widgets, a widget the person can't see, or the first widget not ready (by its place, from 1). */
export function problemOf(name: string, widgets: WidgetView[]): { key: string; place?: number } | null {
  const n = name.trim();
  if (!n || n.length > MAX_NAME) return { key: 'dashboards.err.name' };
  if (widgets.length > MAX_WIDGETS) return { key: 'dashboards.err.tooMany' };
  const hidden = widgets.findIndex((w) => !w.available);
  if (hidden >= 0) return { key: 'dashboards.err.blocked', place: hidden + 1 };
  for (let i = 0; i < widgets.length; i++) {
    const key = validateWidget(widgets[i]);
    if (key) return { key, place: i + 1 };
  }
  return null;
}

/** The widgets to draw, every one in its place: a widget the person can't see becomes a bare placeholder (same place and size), so the layout doesn't jump. */
export function visibleWidgets(widgets: WidgetView[]): WidgetView[] {
  return widgets.map((w) => (w.available ? w : { id: w.id, type: w.type, width: w.width, available: false }));
}

/** The widgets as the server takes them. */
export const toInput = (widgets: WidgetView[]): DashboardInput['widgets'] => widgets.map(({ available: _available, ...rest }) => rest);

/** The report view's address for a report widget: its choices and columns filled in. */
export function reportLink(key: string, choices: ReportChoices | null | undefined, columns: string[] | null | undefined): string {
  const q = new URLSearchParams(paramsFromChoices(choices ?? {}));
  if (columns && columns.length > 0) q.set('cols', columns.join(','));
  const text = q.toString();
  return `/reports/${key}${text ? `?${text}` : ''}`;
}

/** A queue widget's request: the work order list's own query for the stored address (the same parser the list page uses), ten rows; and the list's link. */
export function queueRequest(query: string | null | undefined, can: Can): { path: string; query: PagedQuery; link: string } {
  const text = (query ?? '').replace(/^\?/, '');
  return {
    path: '/work-orders',
    query: { ...apiQuery('work-orders', new URLSearchParams(text), can), page: 1, pageSize: MAX_QUEUE_ROWS },
    link: text ? `/work-orders?${text}` : '/work-orders',
  };
}

/** One parameter of a stored list address ("" when it has none). */
export const queryParam = (query: string | null | undefined, key: string): string => new URLSearchParams((query ?? '').replace(/^\?/, '')).get(key) ?? '';

/** The address with one parameter set, or dropped when the value is empty. */
export function withQueryParam(query: string | null | undefined, key: string, value: string | null): string {
  const q = new URLSearchParams((query ?? '').replace(/^\?/, ''));
  if (value) q.set(key, value); else q.delete(key);
  return q.toString();
}
