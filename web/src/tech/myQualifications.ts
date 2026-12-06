import { stateLabel, type QualificationState } from '@/pages/people/qualifications';
import { pick } from '@/components/bilingual';
import type { MyQualification, TechBundle } from './types';

/**
 * My qualifications on the phone (0.41.0): the bundle's row as the web's state labels read it (their words and colours, the server's gender-neutral Arabic).
 * Ended and Not started name a date; the bundle's row carries the dates, so the label gets its `on` from them.
 */
export function qualificationState(q: MyQualification): QualificationState {
  const on = q.state === 'Ended' || q.state === 'Ending' ? q.expiresOn ?? null : q.state === 'NotStarted' ? q.issuedOn : null;
  return { status: q.state, on, daysLeft: q.state === 'Ending' ? q.daysLeft ?? null : null };
}

/** "Valid", "Ending in 10 days", "Ended on 30 Nov 2026", "Starts on 5 Jan 2027" or "None recorded". */
export const qualificationLine = (q: MyQualification, t: (key: string, options?: Record<string, unknown>) => string, formatDate: (d: string) => string): string =>
  stateLabel(qualificationState(q), t, formatDate);

/** The phone home screen's My qualifications button: only once the person has a qualification recorded (nothing set up, no new button). */
export const showMyQualifications = (bundle: Pick<TechBundle, 'myQualifications'> | null | undefined): boolean => (bundle?.myQualifications?.length ?? 0) > 0;

/** The list in the reader's language, sorted by the name they read: the bundle carries both names, so a language change offline needs no sync. */
export function sortedQualifications(list: MyQualification[], lang?: string): (MyQualification & { shown: string })[] {
  return list.map((q) => ({ ...q, shown: pick(q.name, q.nameAr, lang) })).sort((a, b) => a.shown.localeCompare(b.shown, lang));
}
