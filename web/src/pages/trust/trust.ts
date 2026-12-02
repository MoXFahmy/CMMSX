import { ApiError } from '@/api/client';
import { fmtDate } from '@/components/utils';
import { fmtDateIn, fmtDateTimeIn } from '@/operator/certificate';
import { dateLocale } from '@/language';

/**
 * The public trust page and the verify page (0.30.0). The text awaits the owner's approval (D4, R69): the page ships hidden (D9) and
 * the owner supplies the security contact. Every sentence matches docs/SECURITY_AND_BACKUPS.md.
 */

/** What `GET /api/trust/info` answers. */
export type TrustInfo = { published: boolean; securityContact: string | null };
export const TRUST_INFO_KEY = ['trust-info'];

/** The day the text was last reviewed against the stack (a constant, so the owner sees it in the draft). */
export const LAST_UPDATED = '2026-12-02';

/** "coming-soon" until the owner publishes the page (and while the answer is missing); the verify page never asks. */
export const trustView = (info: TrustInfo | null | undefined): 'coming-soon' | 'page' => (info?.published === true ? 'page' : 'coming-soon');

/** The sign-in footer's link and the security page's link show only once the page is published. */
export const showTrustLink = (info: TrustInfo | null | undefined): boolean => trustView(info) === 'page';

export type TrustItem = { key: string; kind: 'p' | 'li' };
export type TrustSection = { id: string; title: string; items: TrustItem[] };

const p = (id: string, n: number): TrustItem => ({ key: `trust.${id}.p${n}`, kind: 'p' });
const li = (id: string, n: number): TrustItem => ({ key: `trust.${id}.i${n}`, kind: 'li' });
const range = (n: number) => Array.from({ length: n }, (_, i) => i + 1);

/** The eight sections of the page (§7.5), in order. The last-updated line closes the page. */
export function sections(): TrustSection[] {
  const section = (id: string, items: TrustItem[]): TrustSection => ({ id, title: `trust.${id}.title`, items });
  return [
    section('where', [p('where', 1), p('where', 2), p('where', 3)]),
    section('encryption', [p('encryption', 1), p('encryption', 2), p('encryption', 3)]),
    section('backups', [p('backups', 1), ...range(6).map((n) => li('backups', n)), p('backups', 2), p('backups', 3)]),
    section('access', [p('access', 1), ...range(7).map((n) => li('access', n)), p('access', 2), ...range(7).map((n) => li('access2', n)), p('access', 3), p('access', 4)]),
    section('rights', [p('rights', 1), ...range(3).map((n) => li('rights', n)), p('rights', 2)]),
    section('subprocessors', [p('subprocessors', 1), ...range(3).map((n) => li('subprocessors', n)), p('subprocessors', 2)]),
    section('ai', [p('ai', 1), ...range(4).map((n) => li('ai', n)), p('ai', 2)]),
    section('report', [p('report', 1)]),
  ];
}

// ---- the verify page ----

export type VerifyReview = { kind: 'access-review'; organization: string; signedOffBy: string; signedOffAt: string; people: number; fingerprint: string; timeZone?: string };
export type VerifyDeletion = {
  kind: 'deletion'; clientName: string; deletedAt: string; final: boolean; irelandPurgedAt: string | null; databaseCopiesGoneBy: string; timeZone?: string;
};
export type VerifyResult = VerifyReview | VerifyDeletion;

type T = (key: string, vars?: Record<string, unknown>) => string;
export type Fact = { label: string; value: string };

/** Why a check failed: no record for the code (404), too many tries from this network (429), or anything else (no signal, a server fault). */
export function verifyFailure(e: unknown): 'not-found' | 'rate-limited' | 'error' {
  if (e instanceof ApiError && e.status === 404) return 'not-found';
  if (e instanceof ApiError && e.status === 429) return 'rate-limited';
  return 'error';
}

/** The facts a signed access review confirms: nothing else about it (no names from the review). Times are the organization's own. */
export function reviewFacts(t: T, r: VerifyReview): Fact[] {
  return [
    { label: t('trustVerify.review.organization'), value: r.organization },
    { label: t('trustVerify.review.signedOffBy'), value: r.signedOffBy },
    { label: t('trustVerify.review.signedOffAt'), value: fmtDateTimeIn(r.signedOffAt, r.timeZone, dateLocale()) },
    { label: t('trustVerify.review.people'), value: String(r.people) },
    { label: t('trustVerify.review.fingerprint'), value: r.fingerprint },
  ];
}

/** The facts a deletion certificate confirms. Days are the client's own; the "gone by" date is only a day. */
export function deletionFacts(t: T, d: VerifyDeletion): Fact[] {
  return [
    { label: t('trustVerify.deletion.clientName'), value: d.clientName },
    { label: t('trustVerify.deletion.deletedAt'), value: fmtDateTimeIn(d.deletedAt, d.timeZone, dateLocale()) },
    { label: t('trustVerify.deletion.status'), value: t(d.final ? 'trustVerify.deletion.final' : 'trustVerify.deletion.provisional') },
    { label: t('trustVerify.deletion.irelandPurgedAt'), value: d.irelandPurgedAt ? fmtDateIn(d.irelandPurgedAt, d.timeZone, dateLocale()) : t('trustVerify.deletion.irelandPending') },
    { label: t('trustVerify.deletion.databaseCopiesGoneBy'), value: fmtDate(d.databaseCopiesGoneBy) },
  ];
}

/**
 * The link for the security contact: `mailto:`, `https:` and `tel:` links as they are, a bare e-mail address as `mailto:`. Anything else gets no
 * link (the server drops it anyway, so this is a second guard against a `javascript:` link).
 */
export function contactHref(contact: string | null | undefined): string | null {
  const c = contact?.trim();
  if (!c || /[\s\u0000-\u001f\u007f]/.test(c)) return null;
  if (/^(mailto:[^@:/]+@[^@:/]+\.[^@:/]+|https:\/\/\S+|tel:\+?[0-9()\-.]{3,})$/i.test(c)) return c;
  return /^[^@:/]+@[^@:/]+\.[^@:/]+$/.test(c) ? `mailto:${c}` : null;
}
