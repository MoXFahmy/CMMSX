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

/** The header the client app sends on every request once `/auth/me` has answered (0.30.1, R22): the visit it loaded, or {@link NO_VISIT}. */
export const EXPECTED_VISIT_HEADER = 'X-Expected-Visit';
/** What {@link EXPECTED_VISIT_HEADER} says for a page loaded without a support visit (an ordinary sign-in). */
export const NO_VISIT = 'none';
/** The code of the server's 409 for a request whose sign-in is no longer the one this page loaded. */
export const VISIT_CHANGED_CODE = 'visit-changed';

/**
 * The visit this page loaded under: undefined until `/auth/me` has answered (nothing sent), null when it said there is no support visit,
 * else the visit's id.
 */
let loadedVisit: string | null | undefined;
export const setLoadedVisit = (id: string | null | undefined) => { loadedVisit = id; };

/** What `/auth/me` says the page loaded under: its visit's id, null for an ordinary sign-in, undefined when there is no answer (signed out). */
export const loadedVisitOf = (me: { support?: Support | null } | null | undefined): string | null | undefined =>
  me ? me.support?.visitId ?? null : undefined;

/** The {@link EXPECTED_VISIT_HEADER} value to send: none before `/auth/me` has answered, else the loaded visit or {@link NO_VISIT}. */
export const expectedVisit = (): string | undefined => (loadedVisit === undefined ? undefined : loadedVisit ?? NO_VISIT);

/**
 * Two tabs, then the operator opens another client (or someone signs in in another tab): the browser's one cookie now belongs to another
 * sign-in. The server refuses such a request with 409 {@link VISIT_CHANGED_CODE} before anything runs; the page then reloads from the top.
 */
export const isVisitChanged = (status: number, body: unknown): boolean =>
  status === 409 && (body as { code?: unknown } | null | undefined)?.code === VISIT_CHANGED_CODE;
