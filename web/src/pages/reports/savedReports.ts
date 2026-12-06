import { del, get, post, put } from '@/api/client';

/** A report's choices as the server keeps them (0.36.0). A preset, when there is one, stands in for the dates. */
export type ReportChoices = {
  preset?: string | null; from?: string | null; to?: string | null; siteId?: string | null; groupBy?: string | null; days?: number | null; assetId?: string | null;
  year?: number | null; components?: boolean | null; costCentreId?: string | null; assetGroupId?: string | null; categoryId?: string | null;
  /** 0.41.0 (Expiring qualifications): a trade, and false = ended ones left out (ticked is the report's default and is not kept). */
  tradeId?: string | null; showEnded?: boolean | null;
};

export type SavedReport = {
  id: string; name: string; reportKey: string; reportTitle: string; choices: ReportChoices; columns: string[] | null;
  ownerUserId: string; ownerName: string | null; sharedRoleIds: string[]; mine: boolean; canEdit: boolean; createdAt: string; updatedAt: string | null;
};

export type SavedReportInput = { name: string; reportKey: string; choices: ReportChoices; columns: string[] | null; sharedRoleIds: string[] };

export const listSavedReports = () => get<SavedReport[]>('/saved-reports');
export const shareRoles = () => get<{ id: string; name: string }[]>('/saved-reports/share-roles');
export const createSavedReport = (input: SavedReportInput) => post<{ id: string }>('/saved-reports', input);
export const updateSavedReport = (id: string, input: SavedReportInput) => put<{ id: string }>(`/saved-reports/${id}`, input);
export const deleteSavedReport = (id: string) => del(`/saved-reports/${id}`);

/** The words of a period: a preset's name, or "Custom" for chosen dates. */
export function presetLabel(key: string | null | undefined, t: (k: string) => string): string {
  return key ? t(`rep.presets.${key}`) : t('rep.presets.custom');
}

/**
 * The columns to keep when saving: the ticked ones, in the picker's order. None ticked means every column (null), and so does every column
 * ticked in the report's own order (the original order), so a report that gets a new column later still shows it.
 */
export function columnsToSave(order: string[], picked: Iterable<string>, original?: string[]): string[] | null {
  const ticked = new Set(picked);
  const keep = order.filter((k) => ticked.has(k));
  if (keep.length === 0) return null;
  return original && keep.length === original.length && keep.every((k, i) => k === original[i]) ? null : keep;
}

/** Moves a ticked column up (-1) or down (1) past the next ticked one; an unticked column has no place in the order to move. */
export function moveColumn(order: string[], picked: Iterable<string>, key: string, by: -1 | 1): string[] {
  const ticked = new Set(picked);
  const from = order.indexOf(key);
  if (from < 0 || !ticked.has(key)) return order;
  let to = from + by;
  while (to >= 0 && to < order.length && !ticked.has(order[to])) to += by;
  if (to < 0 || to >= order.length) return order;
  const next = [...order];
  [next[from], next[to]] = [next[to], next[from]];
  return next;
}

/** What the column picker shows: the chosen columns first, in their order (those the report no longer has dropped), then the others in report order. */
export function arrangeColumns(reportKeys: string[], chosen: string[] | null): { order: string[]; picked: string[] } {
  const known = [...new Set(chosen ?? [])].filter((k) => reportKeys.includes(k));
  if (known.length === 0) return { order: reportKeys, picked: reportKeys };
  return { order: [...known, ...reportKeys.filter((k) => !known.includes(k))], picked: known };
}

/** A result's columns as chosen, in the chosen order (the server's rule); every column when none of the chosen exists. */
export function shownColumns<T extends { key: string }>(columns: T[], chosen: string[] | null): T[] {
  if (!chosen || chosen.length === 0) return columns;
  const byKey = new Map(columns.map((c) => [c.key, c]));
  const kept = [...new Set(chosen)].map((k) => byKey.get(k)).filter((c): c is T => !!c);
  return kept.length > 0 ? kept : columns;
}

/** What the report view has chosen, as it holds it: text boxes, the empty string for "not chosen". */
export type ViewChoices = {
  hasRange: boolean; preset: string; from: string; to: string; siteId?: string; groupBy?: string; days?: string | number; assetId?: string; year?: string;
  components?: string; costCentreId?: string; assetGroupId?: string; categoryId?: string; tradeId?: string; showEnded?: string;
};

/** The choices to save from the view: a preset instead of its dates; anything not chosen is left out. */
export function choicesFromView(v: ViewChoices): ReportChoices {
  const text = (s?: string) => (s ? s : null);
  const num = (s?: string | number) => (s === undefined || s === '' ? null : Number(s));
  return {
    preset: v.hasRange && v.preset ? v.preset : null,
    from: v.hasRange && !v.preset ? text(v.from) : null,
    to: v.hasRange && !v.preset ? text(v.to) : null,
    siteId: text(v.siteId), groupBy: text(v.groupBy), days: num(v.days), assetId: text(v.assetId), year: num(v.year),
    components: v.components === 'true' ? true : null, costCentreId: text(v.costCentreId), assetGroupId: text(v.assetGroupId), categoryId: text(v.categoryId),
    tradeId: text(v.tradeId), showEnded: v.showEnded === 'false' ? false : null,
  };
}

/** The report view's address parameters for saved choices (the same ones the view reads). */
export function paramsFromChoices(c: ReportChoices): Record<string, string> {
  const out: Record<string, string> = {};
  const add = (k: string, v: string | number | boolean | null | undefined) => { if (v !== null && v !== undefined && v !== '' && v !== false) out[k] = String(v); };
  if (c.preset) add('preset', c.preset); else { add('from', c.from); add('to', c.to); }
  add('siteId', c.siteId); add('groupBy', c.groupBy); add('days', c.days); add('assetId', c.assetId); add('year', c.year);
  add('components', c.components); add('costCentreId', c.costCentreId); add('assetGroupId', c.assetGroupId); add('categoryId', c.categoryId);
  add('tradeId', c.tradeId);
  // Unlike the others, false is the choice worth keeping: show-ended is ticked unless the address says 'false'.
  if (c.showEnded === false) out.showEnded = 'false';
  return out;
}

/** The address that opens a saved report: its report with its choices and columns filled in. */
export function savedLink(s: SavedReport): string {
  const q = new URLSearchParams(paramsFromChoices(s.choices));
  if (s.columns && s.columns.length > 0) q.set('cols', s.columns.join(','));
  const text = q.toString();
  return `/reports/${s.reportKey}${text ? `?${text}` : ''}`;
}
