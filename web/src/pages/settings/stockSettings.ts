import type { StockClass } from '@/pages/inventory/stockLevels';

/** The service levels the server accepts (`StockMath.ServiceLevelChoices`). */
export const SERVICE_LEVEL_CHOICES = [90, 95, 97.5, 98, 99, 99.5];
/** The classes, lowest first (the order of the form). */
export const CLASS_ORDER: StockClass[] = ['Low', 'Medium', 'High', 'Critical'];

/** What GET /settings/stock sends and PUT /settings/stock takes (the whole object). `orderingCost` null leaves the economic order quantity off. */
export type StockSettingsDoc = {
  serviceLevels: Record<StockClass, number>; historyMonths: number; defaultLeadTimeDays: number; orderCoverDays: number; orderingCost: number | null; holdingRatePercent: number;
  slowMovingDays: number; obsoleteDays: number; criticalSpareMinimum: number; unlinkedClass: StockClass; needsApproval: boolean;
};
export type StockRunResult = { levels: number; withNumbers: number; seconds: number };

/** The form as edited: a number field is '' while it is being retyped, and a blank ordering cost means off. */
export type StockDraft = {
  serviceLevels: Record<StockClass, number>; historyMonths: number | ''; defaultLeadTimeDays: number | ''; orderCoverDays: number | ''; orderingCost: number | ''; holdingRatePercent: number | '';
  slowMovingDays: number | ''; obsoleteDays: number | ''; criticalSpareMinimum: number | ''; unlinkedClass: StockClass; needsApproval: boolean;
};

export const DEFAULT_DRAFT: StockDraft = {
  serviceLevels: { Low: 90, Medium: 95, High: 97.5, Critical: 99 }, historyMonths: 12, defaultLeadTimeDays: 30, orderCoverDays: 90, orderingCost: '', holdingRatePercent: 20,
  slowMovingDays: 180, obsoleteDays: 730, criticalSpareMinimum: 1, unlinkedClass: 'Medium', needsApproval: true,
};

/** A problem: the locale key (under `stockSettings.`) and the values it shows. */
export type Problem = { key: string; values?: Record<string, number> };

const whole = (v: number | ''): v is number => typeof v === 'number' && Number.isInteger(v);

/** What is wrong with the draft, field by field (the server's own rules): none when it can be saved. */
export function validate(d: StockDraft): Partial<Record<keyof StockDraft, Problem>> {
  const p: Partial<Record<keyof StockDraft, Problem>> = {};
  if (CLASS_ORDER.some((c) => !SERVICE_LEVEL_CHOICES.includes(d.serviceLevels[c]))) p.serviceLevels = { key: 'errServiceLevel' };
  const historyOk = whole(d.historyMonths) && d.historyMonths >= 6 && d.historyMonths <= 36;
  if (!historyOk) p.historyMonths = { key: 'errHistory' };
  if (!whole(d.defaultLeadTimeDays) || d.defaultLeadTimeDays < 1 || d.defaultLeadTimeDays > 365) p.defaultLeadTimeDays = { key: 'errLeadTime' };
  if (!whole(d.orderCoverDays) || d.orderCoverDays < 7 || d.orderCoverDays > 365) p.orderCoverDays = { key: 'errCover' };
  if (d.orderingCost !== '' && (typeof d.orderingCost !== 'number' || !(d.orderingCost >= 0))) p.orderingCost = { key: 'errCost' };
  if (!whole(d.holdingRatePercent) || d.holdingRatePercent < 1 || d.holdingRatePercent > 100) p.holdingRatePercent = { key: 'errHolding' };
  const slowOk = whole(d.slowMovingDays) && d.slowMovingDays >= 30 && d.slowMovingDays <= 730;
  if (!slowOk) p.slowMovingDays = { key: 'errSlow' };
  else if (historyOk && (d.slowMovingDays as number) > (d.historyMonths as number) * 30) p.slowMovingDays = { key: 'errSlowHistory', values: { days: (d.historyMonths as number) * 30 } };
  if (!whole(d.obsoleteDays) || d.obsoleteDays > 1825 || (slowOk && d.obsoleteDays <= (d.slowMovingDays as number))) p.obsoleteDays = { key: 'errObsolete' };
  if (!whole(d.criticalSpareMinimum) || d.criticalSpareMinimum < 1 || d.criticalSpareMinimum > 100) p.criticalSpareMinimum = { key: 'errMinimum' };
  return p;
}

/** Saving is only allowed once the form shows what the server holds (never the defaults it started with), and not while a save or a recalculation runs. */
export const canSave = (seeded: boolean, busy: 'save' | 'run' | null) => seeded && busy === null;

/** The form's first values: the server's settings, taken once (copies). After that, null: a refetch never replaces what the person is editing. */
export const seedDraft = (seeded: boolean, doc: StockSettingsDoc | undefined): StockDraft | null =>
  seeded || !doc ? null : { ...doc, serviceLevels: { ...doc.serviceLevels }, orderingCost: doc.orderingCost ?? '' };

/** The whole object the server takes: a blank ordering cost is null (off). Call it only on a draft with no problems. */
export const toPayload = (d: StockDraft): StockSettingsDoc => ({
  serviceLevels: { ...d.serviceLevels }, historyMonths: d.historyMonths as number, defaultLeadTimeDays: d.defaultLeadTimeDays as number, orderCoverDays: d.orderCoverDays as number,
  orderingCost: d.orderingCost === '' ? null : d.orderingCost, holdingRatePercent: d.holdingRatePercent as number, slowMovingDays: d.slowMovingDays as number,
  obsoleteDays: d.obsoleteDays as number, criticalSpareMinimum: d.criticalSpareMinimum as number, unlinkedClass: d.unlinkedClass, needsApproval: d.needsApproval,
});
