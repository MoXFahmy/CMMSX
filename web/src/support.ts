import type { TFunction } from 'i18next';
import i18n from '@/i18n';

/** What `/auth/me` says on the CWorks operator's own support session (0.30.1); null for everyone else. */
export type Support = { visitId: string; clientId: string; clientName: string; operatorName: string };

/** The operator's strip: where they are and as whom. */
export const supportStrip = (support: Support, t: TFunction): string =>
  t('support.strip', { client: support.clientName, name: support.operatorName });

/** The line the client's own people see while CWorks is inside (names as written; the Arabic comma in Arabic), or null when nobody is. */
export function supportBanner(names: readonly string[] | null | undefined, t: TFunction): string | null {
  if (!names || names.length === 0) return null;
  return t('support.banner', { names: names.join(i18n.language?.startsWith('ar') ? '، ' : ', ') });
}

/** The headers the client app sends on every request once `/auth/me` has answered (0.30.1, R22; the person added in 0.30.2): the visit it loaded, or {@link NO_VISIT}, and the person. */
export const EXPECTED_VISIT_HEADER = 'X-Expected-Visit';
export const EXPECTED_USER_HEADER = 'X-Expected-User';
/** What {@link EXPECTED_VISIT_HEADER} says for a page loaded without a support visit (an ordinary sign-in). */
export const NO_VISIT = 'none';
/** The code of the server's 409 for a request whose sign-in is no longer the one this page loaded. */
export const VISIT_CHANGED_CODE = 'visit-changed';

/** The person and support visit (null for an ordinary sign-in) a page loaded under. */
export type Loaded = { userId: string; visitId: string | null };

/** What this page loaded under: undefined until `/auth/me` has answered (nothing sent), and again after sign-out. */
let loaded: Loaded | undefined;
export const setLoaded = (l: Loaded | undefined) => { loaded = l; };

/** What `/auth/me` says the page loaded under, or undefined when there is no answer (signed out). */
export const loadedOf = (me: { user: { id: string }; support?: Support | null } | null | undefined): Loaded | undefined =>
  me ? { userId: me.user.id, visitId: me.support?.visitId ?? null } : undefined;

/** The headers to send: none before `/auth/me` has answered, else the loaded visit (or {@link NO_VISIT}) and the loaded person. */
export const expectedHeaders = (): Record<string, string> =>
  loaded === undefined ? {} : { [EXPECTED_VISIT_HEADER]: loaded.visitId ?? NO_VISIT, [EXPECTED_USER_HEADER]: loaded.userId };

/**
 * Two tabs, then the operator opens another client (or someone signs in in another tab): the browser's one cookie now belongs to another
 * sign-in. The server refuses such a request with 409 {@link VISIT_CHANGED_CODE} before anything runs; the page then reloads from the top.
 */
export const isVisitChanged = (status: number, body: unknown): boolean =>
  status === 409 && (body as { code?: unknown } | null | undefined)?.code === VISIT_CHANGED_CODE;
