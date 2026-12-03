import type { NameplateReadingView, NameplateSaveInput, NameplateStatus, Proposal, ProposalRow } from '@/api/types';
import { formatRating } from '@/components/specs';

/**
 * The nameplate review's rules (0.32.0), shared by the office web and the phone. Pure. Nothing is saved without the person's Save,
 * and only the rows they ticked are sent.
 */
export type ReviewRow = ProposalRow & { value: string | null; ticked: boolean };

/** Same as now, or not on the plate: nothing to save, so no tick and never sent. */
export const nothingToSave = (r: ProposalRow) => r.state === 'Same' || r.state === 'NotOnPlate';

/** The rows as the server proposed them: its ticks, each value starting at the plate's. */
export function initialRows(p: Proposal): ReviewRow[] {
  return p.rows.map((r) => ({ ...r, value: r.proposed ?? null, ticked: r.ticked && !nothingToSave(r) }));
}

/** A new value for a row; editing (clearing included) ticks it. Rows with nothing to save can't be edited. */
export function editRow(rows: ReviewRow[], field: string, value: string): ReviewRow[] {
  return rows.map((r) => (r.field === field && !nothingToSave(r) ? { ...r, value, ticked: true } : r));
}

/**
 * Ticks or unticks a row. Unticking the brand unticks the model too: the plate's model was matched under the plate's brand, so it can't
 * be saved without it (the server's proposal relies on this).
 */
export function toggleRow(rows: ReviewRow[], field: string): ReviewRow[] {
  const target = rows.find((r) => r.field === field);
  if (!target || nothingToSave(target)) return rows;
  const ticked = !target.ticked;
  return rows.map((r) => (r.field === field ? { ...r, ticked } : field === 'brand' && !ticked && r.field === 'model' ? { ...r, ticked: false } : r));
}

/**
 * "Also on the plate" in the review: its text and its own tick (ruling R30). It starts ticked, since the proposal is the asset's text plus
 * the plate's new lines, so saving it only adds; editing it (clearing included) ticks it.
 */
export type AlsoRow = { text: string; ticked: boolean };
export const initialAlso = (p: Proposal): AlsoRow => ({ text: p.alsoOnPlate ?? '', ticked: true });
export const editAlso = (_also: AlsoRow, text: string): AlsoRow => ({ text, ticked: true });
export const toggleAlso = (also: AlsoRow): AlsoRow => ({ ...also, ticked: !also.ticked });
/** What Save sends for it: the text when ticked ("" clears the asset's), null when unticked (the asset's text stays as it is). */
export const alsoToSend = (also: AlsoRow): string | null => (also.ticked ? also.text : null);

/**
 * What Save sends: each ticked row with something to save, at its current value. A brand or model keeps its list match only while its
 * value is still the plate's; edited, the server finds or adds it by name. `also` is "Also on the plate" as {@link alsoToSend} gives it:
 * null leaves the asset's text as it is.
 */
export function saveBody(rows: ReviewRow[], also: string | null): NameplateSaveInput {
  return {
    values: rows.filter((r) => r.ticked && !nothingToSave(r))
      .map((r) => ({ field: r.field, value: r.value, matchedId: r.value === r.proposed ? r.matchedId : null })),
    alsoOnPlate: also,
  };
}

/** The unit the plate's value is shown in ("kW" from "14.9 kW"), or "" for a row that has none (brand, serial, text). */
export function unitOf(r: ProposalRow): string {
  if (!r.display || !r.proposed) return '';
  const bare = formatRating(r.proposed, null);
  return r.display.startsWith(`${bare} `) ? r.display.slice(bare.length + 1).trim() : '';
}

/** How often to ask again about a reading. */
export const POLL_MS = 3000;

/** Queued or being read: the answer is still to come. */
export const isWorking = (s?: NameplateStatus | null) => s === 'Queued' || s === 'Reading';

/**
 * TanStack Query's refetch interval for one reading: every 3 s while it is queued or being read; never once it is ready, failed, saved or
 * discarded, or when it is gone or out of reach (404, 403). A dropped connection keeps asking.
 */
export function pollEvery(reading?: NameplateReadingView | null, error?: unknown): number | false {
  const status = (error as { status?: number } | null | undefined)?.status;
  if (status === 404 || status === 403) return false;
  return isWorking(reading?.status) ? POLL_MS : false;
}

/** A save's 400 as messages by row field ("values.power_kw" → "power_kw"; "alsoOnPlate" as it is); null for any other failure. */
export function saveErrors(err: unknown): Record<string, string> | null {
  const fields = (err as { fieldErrors?: Record<string, string> } | null | undefined)?.fieldErrors;
  if (!fields || Object.keys(fields).length === 0) return null;
  return Object.fromEntries(Object.entries(fields).map(([k, v]) => [k.startsWith('values.') ? k.slice('values.'.length) : k, v]));
}
