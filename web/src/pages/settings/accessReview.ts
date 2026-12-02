import { fmtDateIn, fmtDateTimeIn } from '@/operator/certificate';
import { dateLocale } from '@/language';

/** Quarterly access reviews (0.30.0): the shapes the server sends and the plain logic of the screens. */

export type ReviewKey = { prefix: string; createdAt: string; lastUsedAt: string | null; expiresAt: string | null; readOnly: boolean };

/** One CWorks support visit in a review's period (0.30.1); `changes` is how many changes it made. */
export type ReviewVisit = { operatorName: string; startedAt: string; endedAt: string | null; reason: string | null; changes: number };

/** One person or service account in a review. `allSites` true means no site limit (and `sites` is empty). */
export type ReviewRow = {
  personId: string; kind: 'person' | 'service-account' | string; name: string; email: string | null; type: string; roles: string[]; sites: string[]; branches: string[];
  allSites: boolean; twoStep: string[]; lastSignInAt: string | null; createdAt: string; keys: ReviewKey[];
  /** keep, changed or deactivated (the server stores "deactivated"; "deactivate" is the word it is sent). */
  decision: string | null; note: string | null;
};

export type Review = {
  id: string; startedAt: string; startedByName: string; signedOff: boolean; signedOffAt: string | null; signedOffByName: string | null; peopleCount: number;
  total: number; decided: number; fingerprint: string | null; verificationCode: string | null; rewrittenByAnonymisingOn: string | null; rows?: ReviewRow[];
  /** 0.30.1: the CWorks support visits of the period (an empty list for a review signed before 0.30.1). */
  supportVisits?: ReviewVisit[];
};

/** The signed review as the JSON download carries it. */
export type ReviewFile = {
  snapshot: { organization: string; reviewer: string; startedAt: string; signedOffAt: string; cmxVersion: string; rows: ReviewRow[]; supportVisits?: ReviewVisit[] };
  fingerprint: string; verificationCode: string; rewrittenByAnonymisingOn?: string;
  /** The organization's time zone (IANA), beside the signed snapshot: the printed page shows the same days as the public verify page (R70). */
  timeZone?: string;
};

export type Decision = 'keep' | 'changed' | 'deactivated';
type T = (key: string, vars?: Record<string, unknown>) => string;

/** Deactivated, in either word: the server sends "deactivate" and stores "deactivated". */
export const isDeactivated = (decision: string | null | undefined) => decision === 'deactivate' || decision === 'deactivated';

/** A row's decision as one of the three words, or null when there is none yet. */
export function decisionOf(row: Pick<ReviewRow, 'decision'>): Decision | null {
  const d = row.decision?.toLowerCase() ?? null;
  if (d === 'keep' || d === 'changed') return d;
  return isDeactivated(d) ? 'deactivated' : null;
}

/** How many rows have a decision. */
export function progress(rows: Pick<ReviewRow, 'decision'>[]): { decided: number; total: number } {
  return { decided: rows.filter((r) => decisionOf(r) !== null).length, total: rows.length };
}

/** A review can be signed off when it has people and every one has a decision (the server counts the same way). */
export function canSignOff(rows: Pick<ReviewRow, 'decision'>[]): boolean {
  const { decided, total } = progress(rows);
  return total > 0 && decided === total;
}

/** Where the person can reach: "All sites", or their sites and branches. */
export function sitesText(t: T, row: Pick<ReviewRow, 'allSites' | 'sites' | 'branches'>): string {
  if (row.allSites) return t('accessReviews.allSites');
  if (row.sites.length === 0 && row.branches.length === 0) return '—';
  return [row.sites.join(', '), row.branches.join(', ')].filter(Boolean).join(' · ');
}

/** Their two-step methods by name, or "None". */
export function twoStepText(t: T, row: Pick<ReviewRow, 'twoStep'>): string {
  return row.twoStep.length === 0 ? t('accessReviews.method.none') : row.twoStep.map((m) => t(`accessReviews.method.${m}`)).join(', ');
}

/** The public page that confirms a signed review, then the fingerprint, as the printed page ends. */
export function printFooter(code: string, fingerprint: string, origin: string): string {
  return `${verifyLink(code, origin)}  ·  SHA-256 ${fingerprint}`;
}

/** The public page that confirms a printed code (a signed access review's, or a deletion certificate's). */
export function verifyLink(code: string, origin: string): string {
  return `${origin.replace(/\/+$/, '')}/trust/verify?code=${encodeURIComponent(code)}`;
}

/** Where "Changed" opens the person: the Users tab with their form open, or the service account on the API keys tab. */
export const personPath = (row: Pick<ReviewRow, 'personId' | 'kind'>) =>
  row.kind === 'service-account' ? `/settings/api-keys?account=${row.personId}` : `/settings/users?edit=${row.personId}`;

/** What is sent for a decision: the person leaves with "deactivate". */
export const decisionBody = (decision: Decision, note: string) => ({ decision: decision === 'deactivated' ? 'deactivate' : decision, note: note.trim() || null });

/**
 * The review's times as the organization's own days (its time zone, not the printer's browser's), in the reader's language: the same days the
 * public verify page shows.
 */
export function reviewTimes(file: Pick<ReviewFile, 'snapshot' | 'timeZone'>): { started: string; signedOff: string; signedOffDay: string; day: (v: string | null | undefined) => string; at: (v: string) => string } {
  const zone = file.timeZone;
  const locale = dateLocale();
  return {
    started: fmtDateTimeIn(file.snapshot.startedAt, zone, locale), signedOff: fmtDateTimeIn(file.snapshot.signedOffAt, zone, locale),
    signedOffDay: fmtDateIn(file.snapshot.signedOffAt, zone, locale),
    day: (v) => (v ? fmtDateIn(v, zone, locale) : '—'),
    at: (v) => fmtDateTimeIn(v, zone, locale),
  };
}
