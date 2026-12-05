import type { TFunction } from 'i18next';
import i18n from '@/i18n';
import { ApiError } from '@/api/client';
import type { AdoptStyleName, FailureModeDetail, FailureModeInput, FmeaHistoryView, FmeaProposalRow, RpnBandName } from '@/api/types';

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
 * The line under Occurrence: "9 breakdowns on 8 assets in 12 months (1.1 per asset a year). History suggests 7". When the history has nothing to suggest:
 * "Link cause codes to see history" while the mode links none (`linkedCodes`), else "No counted assets in this category yet."
 */
export function historyLine(h: FmeaHistoryView, t: TFunction, linkedCodes: number): string {
  if (h.suggestedOccurrence === null || h.suggestedOccurrence === undefined) return t(linkedCodes > 0 ? 'fmea.history.noAssets' : 'fmea.history.none');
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

// ---------------- Make template and PMs, manuals and the AI's proposals ----------------

/** The work template code "Make template and PMs" starts from: the category's code, the mode's number and the task's number ("PUMP-12" for mode 1, task 2). */
export const adoptCode = (categoryCode: string, modeSeq: number, taskSeq: number) => `${categoryCode}-${modeSeq}${taskSeq}`;

/** The code a manual's template starts from: the category's code, M and the template's number in the reading, two digits ("PUMP-M03"). */
export const manualCode = (categoryCode: string, n: number) => `${categoryCode}-M${String(n).padStart(2, '0')}`;

/**
 * The next free manual codes: `{category}-M{nn}` numbered on from the highest one already used by a work template (so a second manual of the category
 * never clashes with the first one's), skipping any code in use.
 */
export function nextManualCodes(categoryCode: string, used: string[], count: number): string[] {
  const taken = new Set(used.map((c) => c.trim().toUpperCase()));
  const prefix = `${categoryCode}-M`.toUpperCase();
  let n = 0;
  for (const c of taken) {
    const m = c.startsWith(prefix) ? /^\d+$/.exec(c.slice(prefix.length)) : null;
    if (m) n = Math.max(n, Number(m[0]));
  }
  const out: string[] = [];
  while (out.length < count) {
    n += 1;
    const code = manualCode(categoryCode, n);
    if (!taken.has(code.toUpperCase())) out.push(code);
  }
  return out;
}

/** How the adopt dialog names its two PM styles (the server reads them as PerAsset and RoundPerSite). */
export type AdoptStyle = 'perAsset' | 'roundPerSite';
export const ADOPT_STYLE_NAME: Record<AdoptStyle, AdoptStyleName> = { perAsset: 'PerAsset', roundPerSite: 'RoundPerSite' };
/** The most assets one round lists (the server's limit): a site with more gets a round for every 100. */
export const ROUND_SIZE = 100;

/** How many PMs the ticked assets make: one each, or one round per site (a new round every 100 assets). `ticksPerSite` is the ticked count of each site. */
export function adoptPmCount(style: AdoptStyle, ticksPerSite: number[]): number {
  const counts = ticksPerSite.filter((n) => n > 0);
  return style === 'perAsset' ? counts.reduce((a, n) => a + n, 0) : counts.reduce((a, n) => a + Math.ceil(n / ROUND_SIZE), 0);
}

/**
 * The line under the adopt dialog's choices: "Creates 1 template and 12 PMs", "Creates 12 PMs", "Creates 1 template" ("1 PM" in the singular), or "Links
 * the task to the template." for an existing template with no PMs (the press links the task to it).
 */
export function adoptSummary(newTemplate: boolean, pms: number, t: TFunction = i18n.t.bind(i18n) as TFunction): string {
  const count = t('fmea.adopt.pms', { count: pms });
  if (newTemplate && pms > 0) return t('fmea.adopt.summaryBoth', { pms: count });
  if (pms > 0) return t('fmea.adopt.summaryPms', { pms: count });
  return newTemplate ? t('fmea.adopt.summaryTemplate') : t('fmea.adopt.summaryLink');
}

/** The adopt dialog's lead days, as the server allows them (0 to 90, as the PM form). */
export const ADOPT_MAX_LEAD_DAYS = 90;

/** The earliest start date the server takes for a new PM: 366 days before today (a start more than a year back is refused). */
export function earliestStart(today: Date = new Date()): Date {
  const d = new Date(today.getFullYear(), today.getMonth(), today.getDate());
  d.setDate(d.getDate() - 366);
  return d;
}

/** The adopt dialog's fields that show their own error; any other field error the server sends is listed under the choices. */
const ADOPT_FIELDS = new Set(['code', 'name', 'existingTemplateId', 'assetIds', 'frequency', 'unit', 'startDate', 'leadDays']);
export const adoptOtherErrors = (errors: Record<string, string>): string[] =>
  Object.entries(errors).filter(([k, m]) => !ADOPT_FIELDS.has(k) && !!m).map(([, m]) => m);

/**
 * A refusal as the planner should read it: a validation answer's own messages (which row or limit), joined, instead of its generic title ("One or more
 * validation errors occurred."); anything else as it is.
 */
export function refusalError(err: unknown): unknown {
  if (err instanceof ApiError) {
    const messages = Object.values(err.fieldErrors).filter((m) => !!m && m.trim() !== '');
    if (messages.length > 0) return new Error(messages.join(' '));
  }
  return err;
}

/** The template's name from the task's text, clipped to the work template name limit (300). */
export const TEMPLATE_NAME_MAX = 300;
export const clipName = (text: string, max = TEMPLATE_NAME_MAX) => (text.length > max ? text.slice(0, max).trimEnd() : text);

/** The most pages a manual may have (the server's stop): a page count outside 1 to 600 is not trusted. */
export const MAX_MANUAL_PAGES = 600;

/**
 * The page a step or template can be opened at: a whole number from 1 to the manual's page count, and only when the page count itself is known and 1 to 600.
 * Anything else (missing, 0, negative, past the last page) is unknown: no page is ever guessed.
 */
export function usablePage(page: number | null | undefined, pageCount?: number | null): number | null {
  if (typeof page !== 'number' || !Number.isInteger(page) || page < 1) return null;
  if (typeof pageCount !== 'number' || !Number.isInteger(pageCount) || pageCount < 1 || pageCount > MAX_MANUAL_PAGES) return null;
  return page <= pageCount ? page : null;
}

/** "p. 7", or "page ?" when the page is unknown. */
export const pageLabel = (page: number | null | undefined, t: TFunction = i18n.t.bind(i18n) as TFunction): string =>
  typeof page === 'number' && page >= 1 ? t('fmea.page', { n: page }) : t('fmea.pageUnknown');

/** The address of a manual opened at a page: the browser's PDF viewer reads the #page. */
export const pageLink = (attachmentId: string, page: number) => `/api/attachments/${attachmentId}/content#page=${page}`;

/** Whether any proposal is still waiting or being read: the lists refresh on their own while it is so. */
export const isWorking = (rows: Pick<FmeaProposalRow, 'status'>[] | undefined) => !!rows?.some((r) => r.status === 'Queued' || r.status === 'Reading');

/** How often the lists ask again while something is working (milliseconds), or false to stop. */
export const POLL_MS = 4000;
export const pollEvery = (rows: Pick<FmeaProposalRow, 'status'>[] | undefined): number | false => (isWorking(rows) ? POLL_MS : false);

/** Whether a proposal row offers "Try again": only the server's `canRetry` (the AI didn't answer). */
export const showRetry = (row: Pick<FmeaProposalRow, 'status' | 'canRetry'>, canManage: boolean) => canManage && row.status === 'Failed' && row.canRetry;

/** The failure modes linked to a cause code as one line, "Pumps: Bearing seizure · Fans: Bearing noise"; null when it has none. */
export function linkedModesLine(rows: { failureCodeId: string; modes: string[] }[] | undefined, failureCodeId: string): string | null {
  const modes = rows?.find((r) => r.failureCodeId === failureCodeId)?.modes ?? [];
  return modes.length > 0 ? modes.join(' · ') : null;
}
