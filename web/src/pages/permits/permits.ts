import type { TFunction } from 'i18next';
import type { GasReading, PermitAnswer, PermitStatus, PermitTypeRow } from '@/api/types';
import { pick } from '@/components/bilingual';
import { zonedPickerToIso } from '@/components/zoned';
import { toneMantine } from '@/components/tones';
import { permitShown, permitTone } from '@/pages/work/safetyTab';

/** What a permit shows as: its status, or Expired for an Issued permit past its end (not stored; the sweep suspends it within a minute). */
export type ShownStatus = PermitStatus | 'Expired';

export const shownStatus = (p: { status: PermitStatus; validTo: string | null }, now: Date): ShownStatus => permitShown(p, now);

/** The Mantine colour of a shown status (the same tone its chip has). */
export const statusColor = (s: ShownStatus): string => toneMantine(permitTone(s));

/** Whole minutes left, a part minute counting as one while the permit is still valid. */
export const minutesLeft = (validTo: string, now: Date): number => Math.ceil((new Date(validTo).getTime() - now.getTime()) / 60_000);

/** "1 h 20 min", "2 h", "5 min". */
export function durationText(minutes: number, t: TFunction): string {
  const h = Math.floor(minutes / 60);
  const m = minutes % 60;
  if (h > 0 && m > 0) return t('permits.timeHM', { h, m });
  return h > 0 ? t('permits.timeH', { h }) : t('permits.timeM', { m });
}

/** "ends in 1 h 20 min", or "ended" at zero or below: never a negative time. */
export const endsInText = (minutes: number, t: TFunction): string => (minutes > 0 ? t('permits.endsIn', { time: durationText(minutes, t) }) : t('permits.ended'));

export const endsIn = (validTo: string, now: Date, t: TFunction): string => endsInText(minutesLeft(validTo, now), t);

/** What the Issue dialog holds: the answers (null = not yet), the readings as typed, whether a passed gas test from the last hour is on file, and who has signed. */
export type IssueForm = {
  answers: (PermitAnswer | null)[]; readings: Record<string, string>; recentTest: boolean;
  issuerSigned: boolean; receiverSigned: boolean; extraSigned: boolean[]; extraNames: string[];
};

/** A typed reading that is a number. */
export const isReading = (v: string | undefined): boolean => v !== undefined && v.trim() !== '' && Number.isFinite(Number(v));

/**
 * What an Issue still needs, one line each: an unanswered question, a gas reading (all of them once a new test is started, or when the type needs a test
 * and none from the last hour is on file), and each signature. The Issue button stays off while any is listed.
 */
export function issueMissing(form: IssueForm, type: Pick<PermitTypeRow, 'questions' | 'gasTestRequired' | 'gasReadings' | 'extraSignatures'>, t: TFunction): string[] {
  const out: string[] = [];
  type.questions.forEach((q, i) => { if (!form.answers[i]) out.push(t('permits.missing.answer', { question: pick(q.text, q.textAr) })); });
  const started = type.gasReadings.some((r) => isReading(form.readings[r.name]));
  if (type.gasReadings.length > 0 && (started || (type.gasTestRequired && !form.recentTest)))
    type.gasReadings.filter((r) => !isReading(form.readings[r.name])).forEach((r) => out.push(t('permits.missing.reading', { name: pick(r.name, r.nameAr) })));
  if (!form.issuerSigned) out.push(t('permits.missing.signature', { role: t('permitSignatureRole.Issuer') }));
  if (!form.receiverSigned) out.push(t('permits.missing.signature', { role: t('permitSignatureRole.Receiver') }));
  type.extraSignatures.forEach((r, i) => {
    const role = pick(r.name, r.nameAr);
    if (!form.extraSigned[i]) out.push(t('permits.missing.signature', { role }));
    else if (!form.extraNames[i]?.trim()) out.push(t('permits.missing.name', { role }));
  });
  return out;
}

/** Any No refuses the issue: every question must be Yes or Not applicable. */
export const answerBlocked = (answers: (PermitAnswer | null)[]): boolean => answers.includes('No');

/** What a Close still needs: the receiver's hand-back (with a name) and the issuer's signature. */
export function closeMissing(form: { handBackSigned: boolean; issuerSigned: boolean; handBackName: string }, t: TFunction): string[] {
  const out: string[] = [];
  if (!form.handBackSigned) out.push(t('permits.missing.signature', { role: t('permitSignatureRole.HandBack') }));
  else if (!form.handBackName.trim()) out.push(t('permits.missing.name', { role: t('permitSignatureRole.HandBack') }));
  if (!form.issuerSigned) out.push(t('permits.missing.signature', { role: t('permitSignatureRole.Issuer') }));
  return out;
}

/** A passed gas test taken in the last 60 minutes (and not in the future): the server's rule for an issue. */
export const recentPassedTest = (tests: { takenAt: string; passed: boolean }[], now: Date): boolean =>
  tests.some((g) => g.passed && now.getTime() - new Date(g.takenAt).getTime() <= 60 * 60_000 && new Date(g.takenAt) <= now);

/**
 * A gas test as it is sent: the instrument, the readings typed (in the type's order) and when they were really taken, read from the picker on the
 * organization's clock (null when none is chosen: the server takes now). The server refuses a time before the request or in the future.
 */
export const gasTestBody = (readings: GasReading[], typed: Record<string, string>, instrument: string, takenAt: string | null, zone: string | undefined) => ({
  instrument: instrument.trim() || null,
  readings: readings.filter((r) => isReading(typed[r.name])).map((r) => ({ name: r.name, value: Number(typed[r.name]) })),
  takenAt: zonedPickerToIso(takenAt, zone),
});
