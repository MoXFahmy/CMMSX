import i18n from '@/i18n';
import type { NameplateReadingView } from '@/api/types';
import type { Subscription } from '@/subscription';
import { EXPECTED_USER_HEADER, isVisitChanged, type Support } from '@/support';
import type { QueuedChange, SendResult } from './outbox';
import type { TechBundle, TechMapData, TechPlaces, TechStock } from './types';
import { isNetworkRefusal, markNetworkRefused } from '@/pages/settings/networks';
import { backgroundHeaders, endedFrom, markSessionEnded } from '@/pages/settings/sessions';

/** Thrown when the server can't be reached, doesn't answer in time, or answers 5xx (the phone keeps working from its copy). */
export class Offline extends Error {}
/** A 5xx answer: there is signal, the server failed. */
export class ServerError extends Offline {}
/** A 403 about the network (0.30.0): an office user outside the organization's allowed networks. The phone keeps its work, as with no signal; the page says why. */
export class NetworkRefused extends Offline {}
/** The request got no answer in time (a slow connection rather than none). */
export class TimedOut extends Offline {}
/** Thrown on 401: the sign-in ended, or (revoked) this device was signed out. */
/** The sign-in ended: `revoked` when the device was signed out (by an administrator, or one session per person); `passwordExpired` (0.25.0) when a new password is needed. */
export class SignedOut extends Error { constructor(public revoked: boolean, public passwordExpired = false) { super('Signed out'); } }

/**
 * What to tell the technician when refreshing the jobs failed: the server's reason (e.g. the account isn't linked to an
 * employee), 'server' when the server failed, or null when there is simply no signal or the sign-in ended (shown elsewhere).
 */
export function refreshProblem(e: unknown): string | null {
  if (e instanceof ServerError) return 'server';
  if (e instanceof Offline || e instanceof SignedOut) return null;
  return e instanceof Error && e.message ? e.message : 'server';
}

/** How long to wait for an answer: with one bar of signal a request can hang for minutes; the phone's copy is better. */
const QUICK_MS = 5_000;
const SEND_MS = 20_000;
const LOAD_MS = 30_000;
const UPLOAD_MS = 60_000;

/** A file upload's time limit: a minute, plus time for the file at about 50 kB/s (a 50 MB video gets about 18 minutes). */
export const uploadTimeoutMs = (bytes: number) => UPLOAD_MS + Math.ceil(bytes / 50);

/** Who this page loaded as (0.30.2): sent on its calls after it knows who is signed in, so a tab whose cookie now belongs to someone else is refused (409 visit-changed). */
let techUser: string | undefined;
export const setTechUser = (id: string | undefined) => { techUser = id; };

/**
 * `user`: the person to name (default: who this page loaded as; null names nobody). `reloadOnChanged: false`: hand the 409 visit-changed answer to the caller instead of reloading.
 * Every call says the web view's version (0.42.0, `X-App-Version`), for the devices list.
 */
async function call(path: string, init: RequestInit | undefined, timeoutMs: number, opts?: { user?: string | null; reloadOnChanged?: boolean }): Promise<Response> {
  // The phone says there is no network (airplane mode): don't wait for a request that can't go anywhere.
  if (typeof navigator !== 'undefined' && navigator.onLine === false) throw new Offline();
  let res: Response;
  const user = opts && opts.user !== undefined ? opts.user : techUser;
  const abort = new AbortController();
  let timedOut = false;
  const timer = setTimeout(() => { timedOut = true; abort.abort(); }, timeoutMs);
  try { res = await fetch(`/api${path}`, { credentials: 'same-origin', ...init, signal: abort.signal, headers: { Accept: 'application/json', 'Accept-Language': i18n.language || 'en', 'X-App-Version': __APP_VERSION__, ...(user ? { [EXPECTED_USER_HEADER]: user } : {}), ...(init?.headers ?? {}) } }); }
  catch { throw timedOut ? new TimedOut() : new Offline(); }
  finally { clearTimeout(timer); }
  const ended = endedFrom(res.headers);
  if (ended) markSessionEnded(ended.kind, ended.minutes); // a session limit (0.30.0): the sign-in page says which
  if (res.status === 401) throw new SignedOut(res.headers.get('X-Session-Revoked') === '1', res.headers.get('X-Password-Expired') === '1');
  if (isNetworkRefusal(res.status, res.headers)) { markNetworkRefused(); throw new NetworkRefused(); }
  if (res.status >= 500) throw new ServerError();
  // This tab belongs to another sign-in now (0.30.2): nothing ran on the server. Reload the technician view onto whoever is signed in.
  if (res.status === 409 && opts?.reloadOnChanged !== false && typeof window !== 'undefined'
    && isVisitChanged(res.status, await res.clone().json().catch(() => undefined))) {
    window.location.assign('/tech/');
    throw new Offline();
  }
  return res;
}

const title = async (res: Response) => { try { return ((await res.json()) as { title?: string }).title ?? `Request failed (${res.status})`; } catch { return `Request failed (${res.status})`; } };

/** Who is signed in (throws Offline or SignedOut). */
/** `background`: the call is made by a timer, not the person (R49), so the server doesn't count it as use. */
/** `mapsOn` (0.42.0): the server has a map style and the organization switched maps on (D4); false from an older server. */
export async function fetchMe(background = false): Promise<{ userId: string; employeeId?: string | null; fullName: string; subscription?: Subscription; support?: Support | null; supportVisits?: string[]; mapsOn: boolean }> {
  const res = await call('/auth/me', { headers: backgroundHeaders(background) }, QUICK_MS, { user: null });
  if (!res.ok) throw new Error(await title(res));
  const me = (await res.json()) as { user: { id: string; fullName: string }; employeeId?: string | null; subscription?: Subscription; support?: Support | null; supportVisits?: string[];
    maps?: { styleUrl: string } | null; tenant?: { settings?: { maps?: { on: boolean } } } };
  return { userId: me.user.id, employeeId: me.employeeId, fullName: me.user.fullName, subscription: me.subscription, support: me.support, supportVisits: me.supportVisits,
    mapsOn: !!me.maps?.styleUrl && !!me.tenant?.settings?.maps?.on };
}

/**
 * My jobs, or null when the phone's copy (etag) is still current. `pending` (0.42.0): how many changes wait on the phone, sent as
 * `X-Pending` for the devices list (with the jobs only).
 */
export async function fetchBundle(etag?: string, background = false, pending?: number): Promise<{ data: TechBundle; etag?: string } | null> {
  const res = await call('/tech/bundle', { headers: { ...(etag ? { 'If-None-Match': etag } : {}), ...(pending !== undefined ? { 'X-Pending': String(pending) } : {}), ...backgroundHeaders(background) } }, LOAD_MS);
  if (res.status === 304) return null;
  if (!res.ok) throw new Error(await title(res));
  return { data: await res.json(), etag: res.headers.get('ETag') ?? undefined };
}

/** The places of my sites, or null when the phone's copy (etag) is still current. */
export async function fetchPlaces(etag?: string, background = false): Promise<{ data: TechPlaces; etag?: string } | null> {
  const res = await call('/tech/places', { headers: { ...(etag ? { 'If-None-Match': etag } : {}), ...backgroundHeaders(background) } }, LOAD_MS);
  if (res.status === 304) return null;
  if (!res.ok) throw new Error(await title(res));
  return { data: await res.json(), etag: res.headers.get('ETag') ?? undefined };
}

/** The phone's map (0.42.0), or null when the phone's copy (etag) is still current. Asked only while maps are on; 404 "Maps are off." otherwise. */
export async function fetchMap(etag?: string, background = false): Promise<{ data: TechMapData; etag?: string } | null> {
  const res = await call('/tech/map', { headers: { ...(etag ? { 'If-None-Match': etag } : {}), ...backgroundHeaders(background) } }, LOAD_MS);
  if (res.status === 304) return null;
  if (!res.ok) throw new Error(await title(res));
  return { data: await res.json(), etag: res.headers.get('ETag') ?? undefined };
}

/** Parts and stock of my sites (0.11.0), or null when the phone's copy (etag) is still current; null too on an older server. */
export async function fetchStock(etag?: string, background = false): Promise<{ data: TechStock; etag?: string } | null> {
  const res = await call('/tech/stock', { headers: { ...(etag ? { 'If-None-Match': etag } : {}), ...backgroundHeaders(background) } }, LOAD_MS);
  if (res.status === 304 || res.status === 404 || res.status === 405) return null;
  if (!res.ok) throw new Error(await title(res));
  return { data: await res.json(), etag: res.headers.get('ETag') ?? undefined };
}

/**
 * My nameplate readings still waiting (0.32.0): queued, being read, ready to check or failed. None without the permission to record
 * nameplates; null from an older server (the phone keeps what it has).
 */
export async function fetchNameplateReadings(background = false): Promise<NameplateReadingView[] | null> {
  const res = await call('/tech/nameplate-readings', { headers: backgroundHeaders(background) }, LOAD_MS);
  if (res.status === 403) return [];
  if (res.status === 404 || res.status === 405) return null;
  if (!res.ok) throw new Error(await title(res));
  return res.json();
}

/** Sends one queued change (and its photo); maps the answer for the sync loop. */
export async function sendChange(c: QueuedChange, file?: Blob): Promise<SendResult> {
  try {
    let res: Response;
    if (c.fileKey) {
      const form = new FormData();
      form.set('clientId', c.clientId);
      form.set('userId', c.userId);
      form.set('at', c.at);
      if (c.workOrderId) form.set('workOrderId', c.workOrderId);
      const p = c.payload as { kind: 'photo' | 'signature' | 'file' | 'nameplate'; signedBy?: string; fileName?: string; taskId?: string; stepText?: string;
        assetId?: string; readingClientId?: string; purpose?: 'isolations-removed' };
      form.set('kind', p.kind);
      // A nameplate photo (0.32.0) names its asset and the press it belongs to (the phone's id for the reading).
      if (p.kind === 'nameplate') {
        if (p.assetId) form.set('assetId', p.assetId);
        if (p.readingClientId) form.set('readingClientId', p.readingClientId);
      }
      // A signature that signs off the job's removed locks (0.40.0) says so; the server stamps every removed, unsigned lock with the queued time.
      if (p.kind === 'signature' && p.purpose) form.set('purpose', p.purpose);
      if (p.signedBy) form.set('signedBy', p.signedBy);
      if (p.taskId) form.set('taskId', p.taskId);
      // The step's text (0.29.1): if the step is removed before the photo arrives, the server keeps the photo with a note naming it.
      if (p.taskId && p.stepText) form.set('stepText', p.stepText.slice(0, 500));
      if (!file) return { kind: 'rejected', message: 'The photo is no longer on this phone.' };
      form.set('file', file, p.fileName ?? `${p.kind}.jpg`);
      res = await call('/tech/files', { method: 'POST', body: form }, uploadTimeoutMs(file.size), { user: c.userId, reloadOnChanged: false });
    } else {
      res = await call('/tech/actions', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ clientId: c.clientId, at: c.at, type: c.type, workOrderId: c.workOrderId, payload: c.payload, userId: c.userId }),
      }, SEND_MS, { user: c.userId, reloadOnChanged: false });
    }
    // The subscription is read-only (0.29.4), or CWorks is still moving the data from 4CSQL (0.29.7): not this change's fault. Keep it; it is sent after renewal or Go live.
    // A shadow organization (0.45.0, X-Subscription: shadow) is not paused: its changes will never be accepted, so the server's title is shown as a refusal.
    if (res.status === 423 && ['read-only', 'setup'].includes(res.headers.get('X-Subscription') ?? '')) return { kind: 'paused' };
    if (res.status === 409) {
      const a = (await res.clone().json().catch(() => ({}))) as { code?: string };
      if (a.code === 'otherUser' || isVisitChanged(res.status, a)) return { kind: 'otherUser' };
    }
    if (!res.ok) return { kind: 'rejected', message: await title(res) };
    const a = (await res.json()) as { status: 'done' | 'rejected'; message?: string; code?: string };
    return a.status === 'done' ? { kind: 'done', message: a.message } : { kind: 'rejected', message: a.message ?? 'Not accepted.', code: a.code };
  } catch (e) {
    if (e instanceof SignedOut) return { kind: 'signedOut', revoked: e.revoked, passwordExpired: e.passwordExpired };
    if (e instanceof ServerError) return { kind: 'retry', serverError: true };
    return e instanceof TimedOut && c.fileKey ? { kind: 'retry', timedOut: true } : { kind: 'retry' };
  }
}

/** Signs this device out on the server (throws Offline when that can't be done now). */
/** The phone's Firebase token for push notifications (0.11.0); ignored when there is no signal (sent again next start). */
export async function sendPushToken(token: string): Promise<void> {
  try { await call('/tech/push-token', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ token }) }, SEND_MS, { reloadOnChanged: false }); } catch { /* next start */ }
}

/** The AI report (0.15.0): suggestions for the completion sheet from the notes (needs a connection; throws Offline, or the server's reason). */
export async function fillReport(workOrderId: string, notes: string): Promise<import('@/components/aiReport').AiReportResult> {
  let res: Response;
  try { res = await call('/ai/report', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ workOrderId, notes }) }, 60_000); }
  catch (e) {
    // The server (or CloudFront in front of it) gave up waiting for Claude: say so in the app's language, never a bare error.
    if (e instanceof ServerError || e instanceof TimedOut) throw new Error(i18n.t('tech.aiNoAnswer'));
    if (e instanceof Offline) throw new Error(i18n.t('tech.aiNeedsConnection'));
    throw e;
  }
  if (!res.ok) throw new Error(await title(res));
  return res.json();
}

export async function logout(): Promise<void> {
  await call('/auth/logout', { method: 'POST' }, SEND_MS);
}
