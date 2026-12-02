import type { TFunction } from 'i18next';
import i18n from '@/i18n';

/** What `/auth/me` says on the CWorks operator's own support session (0.30.1); null for everyone else. */
export type Support = { visitId: string; clientId: string; clientName: string; operatorName: string };

/** The header every response on a support session carries: the visit it belongs to. */
export const SUPPORT_VISIT_HEADER = 'X-Support-Visit';

/** The operator's strip: where they are and as whom. */
export const supportStrip = (support: Support, t: TFunction): string =>
  t('support.strip', { client: support.clientName, name: support.operatorName });

/** The line the client's own people see while CWorks is inside (names as written; the Arabic comma in Arabic), or null when nobody is. */
export function supportBanner(names: readonly string[] | null | undefined, t: TFunction): string | null {
  if (!names || names.length === 0) return null;
  return t('support.banner', { names: names.join(i18n.language?.startsWith('ar') ? '، ' : ', ') });
}

/**
 * Two tabs, then the operator opens another client: the one cookie now belongs to the new visit, so this tab must not save into it. True only
 * when the visit the page loaded and the visit the answer names are both known and differ.
 */
export const visitChanged = (loaded: string | null | undefined, header: string | null | undefined): boolean => !!loaded && !!header && loaded !== header;

let loadedVisit: string | null = null;
/** The visit this page loaded under (`/auth/me`'s `support.visitId`), or null when it isn't a support session. */
export const setLoadedVisit = (id: string | null | undefined) => { loadedVisit = id ?? null; };
export const getLoadedVisit = () => loadedVisit;
