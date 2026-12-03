import type { TFunction } from 'i18next';
import type { Confidence } from './codeSuggest';

export type CodeRef = { id: string; code: string; name: string };
export type PartSuggestion = { partId: string; partNumber: string; name: string; unitOfMeasure?: string | null; quantity: number };

/** POST /api/ai/report (0.15.0): suggestions from the notes, using only the organization's codes and the job's parts. Nothing is saved. */
export type AiReportResult = {
  workDone: string; causeDetails?: string | null; symptom?: CodeRef | null; cause?: CodeRef | null; remedy?: CodeRef | null;
  hours?: number | null; parts: PartSuggestion[];
  /** How sure the answer is of each code (0.31.0); null when that code is null. */
  symptomConfidence?: AiConfidence | null; causeConfidence?: AiConfidence | null; remedyConfidence?: AiConfidence | null;
};
export type AiConfidence = 'low' | 'medium' | 'high';

type ReportFields = { completionNotes: string; causeNotes: string; symptomId: string | null; failureCodeId: string | null; remedyId: string | null };

/** The completion form with the answer's work done, cause details and codes put in; anything the answer leaves empty stays as it was. */
export function applyReport<T extends ReportFields>(values: T, r: AiReportResult): T {
  return {
    ...values,
    completionNotes: r.workDone?.trim() ? r.workDone : values.completionNotes,
    causeNotes: r.causeDetails?.trim() ? r.causeDetails : values.causeNotes,
    symptomId: r.symptom?.id ?? values.symptomId,
    failureCodeId: r.cause?.id ?? values.failureCodeId,
    remedyId: r.remedy?.id ?? values.remedyId,
  };
}

const LEVEL: Record<AiConfidence, Confidence> = { low: 'Low', medium: 'Medium', high: 'High' };
type CodeField = keyof Pick<ReportFields, 'symptomId' | 'failureCodeId' | 'remedyId'>;

/**
 * The codes the answer picked, keyed by the completion form's fields, with how sure it was of each (0.31.0) in the suggestion chips' levels.
 * The page shows the level only while the field still holds the AI's code.
 */
export function aiCodeConfidence(r: AiReportResult): Partial<Record<CodeField, { id: string; confidence: Confidence | null }>> {
  const picks: [CodeField, CodeRef | null | undefined, AiConfidence | null | undefined][] =
    [['symptomId', r.symptom, r.symptomConfidence], ['failureCodeId', r.cause, r.causeConfidence], ['remedyId', r.remedy, r.remedyConfidence]];
  return Object.fromEntries(picks.flatMap(([field, code, c]) => (code ? [[field, { id: code.id, confidence: (c && LEVEL[c]) || null }]] : [])));
}

/** Suggested hours and parts, for the person to add themselves on the web. */
export function reportHints(r: AiReportResult, t: TFunction): string[] {
  return [
    ...(r.hours ? [t('ai.hintHours', { hours: r.hours })] : []),
    ...r.parts.map((p) => t('ai.usePart', { qty: p.quantity, part: `${p.partNumber} · ${p.name}` })),
  ];
}
