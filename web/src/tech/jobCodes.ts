import type { TFunction } from 'i18next';
import type { LastJob, RequiredCodes } from '@/api/types';
import { codeOptions } from '@/components/codes';
import { rankCodes, type CodeHistoryTiers, type CodeKind, type CodeSuggestion, type HistoryRow } from '@/components/codeSuggest';
import type { TechBundle, TechJob } from './types';

/**
 * Symptom, cause and remedy on the phone's completion sheet (0.31.0). Everything comes from the bundle the phone keeps, so the
 * suggestions, the last jobs and the required-code check work without signal.
 */

type CodeList = { id: string; code: string; name: string }[];
type Rules = TechBundle['completionRules'] | undefined;

/** The keys are ids, or "categoryId|maker|model", so they never meet an object's own property names. */
const own = <T>(map: Record<string, T>, key: string | null | undefined): T | undefined => (key ? map[key] : undefined);

/** A job's code history: the bundle's rows under its asset, model and category, and the organization's (as `code-history` answers). Null on an older server's copy. */
export function jobHistory(bundle: TechBundle | undefined, job: TechJob): CodeHistoryTiers | null {
  const h = bundle?.codeHistory, k = job.historyKey;
  if (!h || !k) return null;
  return { asset: own(h.assets, k.assetId) ?? [], model: own(h.models, k.modelKey) ?? [], category: own(h.categories, k.categoryId) ?? [], organization: h.organization };
}

/** The last finished jobs on the job's asset, newest first. */
export const jobLastJobs = (bundle: TechBundle | undefined, job: TechJob): LastJob[] =>
  (bundle?.codeHistory && own(bundle.codeHistory.lastJobs, job.historyKey?.assetId)) ?? [];

/** History codes missing from the phone's list (made inactive or deleted since): never offered, though they still count in the totals. */
function unlisted(h: CodeHistoryTiers, kind: CodeKind, list: CodeList | undefined): Set<string> {
  const listed = new Set((list ?? []).map((c) => c.id));
  const field: keyof HistoryRow = kind === 'Symptom' ? 'symptomId' : kind === 'Cause' ? 'causeId' : 'remedyId';
  return new Set([h.asset, h.model, h.category, h.organization].flat().map((r) => r[field] as string | null).filter((id): id is string => !!id && !listed.has(id)));
}

/** The chips for each field, by the web's rule: causes ranked with the symptom picked in the sheet, remedies with the picked cause. */
export function jobSuggestions(bundle: TechBundle | undefined, job: TechJob, picked: { symptom: string | null; failure: string | null }) {
  const h = jobHistory(bundle, job);
  const rank = (kind: CodeKind, list: CodeList | undefined): CodeSuggestion[] =>
    h ? rankCodes(h, kind, picked.symptom, picked.failure, unlisted(h, kind, list)) : [];
  return { symptom: rank('Symptom', bundle?.symptoms), cause: rank('Cause', bundle?.failureCodes), remedy: rank('Remedy', bundle?.remedies) };
}

/** The chips' names, as the pickers show them ("code · name"). */
export const chipNames = (list: CodeList | undefined): Record<string, string> =>
  Object.fromEntries((list ?? []).map((c) => [c.id, `${c.code} · ${c.name}`]));

/** The cause picker: the causes most often found with the symptom picked in the sheet come first. */
export const causeOptions = (bundle: TechBundle | undefined, symptom: string | null, t: TFunction) =>
  codeOptions(bundle?.failureCodes ?? [], bundle?.codePairs?.symptomCause ?? [], symptom, t);

/** The completion's symptom: a newly picked one is sent; clearing the one the job had sends clearSymptom; otherwise nothing. */
export function symptomChange(job: TechJob, symptom: string | null): { symptomId?: string; clearSymptom?: true } {
  if (symptom) return symptom === job.symptomId ? {} : { symptomId: symptom };
  return job.symptomId ? { clearSymptom: true } : {};
}

/** The organization's rule; a copy from an older server has only the "cause on breakdown work" flag, which the server reads the same way. */
export const codeRule = (rules: Rules): RequiredCodes => rules?.requiredCodes ?? {
  symptom: false, cause: !!rules?.failureCodeOnBreakdown, remedy: false, workTypes: rules?.failureCodeOnBreakdown ? ['Breakdown'] : [], whenAssetWasDown: false,
};

/** Which codes completing this job needs, as the server decides (RequiredCodes.Missing): for the listed kinds of work, or any work the asset was down for. */
export function neededCodes(rules: Rules, job: TechJob, assetWasDown: boolean) {
  const r = codeRule(rules);
  const applies = r.workTypes.includes(job.type) || (r.whenAssetWasDown && assetWasDown);
  return { symptom: applies && r.symptom, cause: applies && r.cause, remedy: applies && r.remedy };
}

/** The codes still missing, in the server's words (the tech.rule texts are the server's, with its Arabic). */
export function missingCodes(rules: Rules, job: TechJob, picked: { symptom: string | null; failure: string | null; remedy: string | null; assetWasDown: boolean }, t: TFunction): string[] {
  const need = neededCodes(rules, job, picked.assetWasDown);
  return [
    need.symptom && !picked.symptom && t('tech.rule.symptom'),
    need.cause && !picked.failure && t(job.type === 'Breakdown' ? 'tech.rule.failureCode' : 'tech.rule.cause'),
    need.remedy && !picked.remedy && t('tech.rule.remedy'),
  ].filter((x): x is string => !!x);
}
