import i18n from '@/i18n';
import { SITE_HEADER, siteHeader } from '@/components/siteSwitch';
import { markPasswordExpired } from '@/pages/auth/signIn';
import { backgroundHeaders, endedFrom, markSessionEnded } from '@/pages/settings/sessions';
import { isNetworkRefusal, markNetworkRefused } from '@/pages/settings/networks';
import { expectedHeaders, isVisitChanged } from '@/support';
export class ApiError extends Error {
  status: number;
  fieldErrors: Record<string, string>;
  /** The parsed error body, for answers that carry more than a message (e.g. the reserved-stock warning). */
  body?: unknown;
  constructor(status: number, message: string, fieldErrors: Record<string, string> = {}, body?: unknown) {
    super(message);
    this.status = status;
    this.fieldErrors = fieldErrors;
    this.body = body;
  }
}

/** Shown when a request gets no answer. The full app needs a connection; the technician view (/tech) works without one. */
export const NO_CONNECTION = 'No connection. Check your signal and try again.';

type Query = Record<string, string | number | boolean | null | undefined | string[]>;

/** Keys whose list is sent as repeated values (`spec=a&spec=b`), because one value may hold a comma; other lists are joined with commas. */
const REPEATED = new Set(['spec']);

export function toQuery(params?: Query): string {
  if (!params) return '';
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v === undefined || v === null || v === '') continue;
    if (Array.isArray(v)) { if (REPEATED.has(k)) v.forEach((x) => sp.append(k, x)); else if (v.length) sp.set(k, v.join(',')); } else sp.set(k, String(v));
  }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

async function parseError(res: Response): Promise<ApiError> {
  let body: { title?: string; errors?: Record<string, string[]> } = {};
  try { body = await res.json(); } catch { /* not JSON */ }
  const fieldErrors: Record<string, string> = {};
  for (const [k, v] of Object.entries(body.errors ?? {})) fieldErrors[k.charAt(0).toLowerCase() + k.slice(1)] = v.join(' ');
  const message = res.status === 403 ? 'You do not have permission to do this.' : body.title ?? `Request failed (${res.status})`;
  return new ApiError(res.status, message, fieldErrors, body);
}

async function request(path: string, init?: RequestInit & { json?: unknown }): Promise<Response> {
  const headers = new Headers(init?.headers);
  let body = init?.body;
  if (init?.json !== undefined) { headers.set('Content-Type', 'application/json'); body = JSON.stringify(init.json); }
  headers.set('Accept', 'application/json');
  headers.set('Accept-Language', i18n.language || 'en'); // the server answers messages in it
  // The site switch: work in one site at a time (unless the call asked for every site, see getAllSites).
  for (const [k, v] of Object.entries(siteHeader())) if (!headers.has(k)) headers.set(k, v);
  // Which sign-in this page loaded (0.30.1, R22; the person 0.30.2): once /auth/me has answered, every call names its CWorks support visit, or "none", and the person. The server
  // refuses a call whose sign-in is now another (the browser's one cookie changed under this tab) before anything runs. Never on the console's
  // paths (its own API goes through operator/api.ts anyway).
  const expected = path.startsWith('/operator') ? {} : expectedHeaders();
  for (const [k, v] of Object.entries(expected)) headers.set(k, v);
  let res: Response;
  // No answer at all (no signal, or the connection dropped): say so, not the browser's "Failed to fetch".
  try { res = await fetch(`/api${path}`, { ...init, headers, body, credentials: 'same-origin' }); }
  catch { throw new ApiError(0, NO_CONNECTION); }
  // An expired password (0.25.0) signs the person out; the sign-in page says why and asks for a new one.
  if (res.status === 401 && res.headers.get('X-Password-Expired') === '1') markPasswordExpired();
  // The organization's session limit ended the sign-in (0.30.0): the sign-in page says which.
  const ended = endedFrom(res.headers);
  if (ended) markSessionEnded(ended.kind, ended.minutes);
  // This network isn't allowed for the person's role (0.30.0): the whole page says so; the session stays, so coming back inside carries on.
  if (isNetworkRefusal(res.status, res.headers)) markNetworkRefused();
  if (res.status === 401 && !path.startsWith('/auth/')) window.dispatchEvent(new Event('cmms:unauthorized'));
  if (!res.ok) {
    const error = await parseError(res);
    // This tab belongs to another sign-in now (0.30.1): nothing ran on the server. Reload from the top, onto whoever is signed in, with no error.
    if (Object.keys(expected).length > 0 && isVisitChanged(res.status, error.body)) { window.location.assign('/'); return new Promise<Response>(() => undefined); }
    throw error;
  }
  return res;
}

/** A file the server makes (an Excel workbook…), with the same headers and error handling as {@link api}. */
export async function apiBlob(path: string, init?: RequestInit): Promise<Blob> {
  return (await request(path, init)).blob();
}

export async function api<T>(path: string, init?: RequestInit & { json?: unknown }): Promise<T> {
  const res = await request(path, init);
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

/** A read a timer makes (polling), not the person: the server doesn't count it as use, so the idle limit still ends an unattended tab. */
export const getBackground = <T>(path: string, q?: Query) => api<T>(path + toQuery(q), { headers: backgroundHeaders(true) });
export const get = <T>(path: string, q?: Query) => api<T>(path + toQuery(q));
/** Like {@link get}, ignoring the site switch: everything the person may see (giving people access, for example). */
export const getAllSites = <T>(path: string, q?: Query) => api<T>(path + toQuery(q), { headers: { [SITE_HEADER]: 'all' } });
export const post = <T>(path: string, json?: unknown) => api<T>(path, { method: 'POST', json: json ?? {} });
export const put = <T>(path: string, json: unknown) => api<T>(path, { method: 'PUT', json });
export const del = (path: string) => api<void>(path, { method: 'DELETE' });
