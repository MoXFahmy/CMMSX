import type { TFunction } from 'i18next';
import type { FailureModeDetail, FailureModeInput, FmeaHistoryView, RpnBandName } from '@/api/types';

/** The RPN bands (0.39.0): high from 200, medium 100 to 199, low below 100. */
export type Band = 'low' | 'medium' | 'high';

export function bandOf(rpn: number): Band {
  return rpn >= 200 ? 'high' : rpn >= 100 ? 'medium' : 'low';
}

/** Band colours (Mantine names): high red, medium orange, low green. */
export function bandColor(b: Band): string {
  return b === 'high' ? 'red' : b === 'medium' ? 'orange' : 'green';
}

/** The server writes the band by name (High, Medium, Low): the lowercase band to colour and label by. */
export function bandOfName(name: RpnBandName): Band {
  return name.toLowerCase() as Band;
}

/** The band's name as the server writes it, from an RPN: the editor's live chip. */
export const bandNameOf = (rpn: number): RpnBandName => (rpn >= 200 ? 'High' : rpn >= 100 ? 'Medium' : 'Low');

/** "Severity 9+" is flagged on any mode with severity 9 or more, whatever its band. */
export const isSevere = (severity: number) => severity >= 9;

const scale = (group: string) => Array.from({ length: 10 }, (_, i) => `fmea.${group}.${i + 1}`);
/** Locale keys of the scale texts, index 0 = rating 1. The occurrence hints are the history table's ("Every 2 months"). */
export const SEVERITY_HINTS = scale('severity');
export const DETECTION_HINTS = scale('detection');
export const OCCURRENCE_HINTS = scale('occurrence');

/** "5 – Asset works with reduced performance": the select's option text. */
export const ratingLabel = (hints: string[], n: number, t: TFunction) => `${n} – ${t(hints[n - 1])}`;

const round1 = (v: number) => String(Math.round(v * 10) / 10);

/**
 * The line under Occurrence: "9 breakdowns on 8 assets in 12 months (1.1 per asset a year). History suggests 7", or "Link failure codes to see history"
 * when the history has nothing to suggest.
 */
export function historyLine(h: FmeaHistoryView, t: TFunction): string {
  if (h.suggestedOccurrence === null || h.suggestedOccurrence === undefined) return t('fmea.history.none');
  return t('fmea.history.line', {
    breakdowns: t('fmea.history.breakdowns', { count: h.breakdowns }),
    assets: t('fmea.history.assets', { count: h.countedAssets }),
    rate: round1(h.perAssetYear ?? 0),
    suggested: h.suggestedOccurrence,
  });
}

/** The editor's starting point for a saved mode, as the save sends it: task ids kept (templates stay linked), every linked code kept (an inactive one too). */
export function toInput(d: FailureModeDetail): FailureModeInput {
  return {
    assetCategoryId: d.assetCategoryId, name: d.name, nameAr: d.nameAr, effect: d.effect, causes: d.causes, controls: d.controls,
    severity: d.severity, occurrence: d.occurrence, detection: d.detection, isActive: d.isActive,
    failureCodeIds: d.codes.map((c) => c.id),
    tasks: d.tasks.map((k) => ({
      id: k.id, description: k.description, descriptionAr: k.descriptionAr, strategy: k.strategy, frequency: k.frequency, unit: k.unit, tradeId: k.tradeId,
      estimatedHours: k.estimatedHours, steps: k.steps.map((s) => ({ description: s.description, descriptionAr: s.descriptionAr ?? null, type: s.type, unit: s.unit ?? null })),
    })),
    rowVersion: d.rowVersion,
  };
}

/** The editor fills its form only from data the server has just sent: never from a cached copy a refetch is still replacing (its rowVersion may be stale), and only once. */
export const readyToFill = (hasData: boolean, isFetching: boolean, alreadyFilled: boolean) => hasData && !isFetching && !alreadyFilled;

/** A new mode's starting values: middle ratings, active, nothing linked. */
export const blankInput = (categoryId: string): FailureModeInput => ({
  assetCategoryId: categoryId, name: '', nameAr: '', effect: '', causes: '', controls: '', severity: 5, occurrence: 5, detection: 5, isActive: true, failureCodeIds: [], tasks: [], rowVersion: null,
});
