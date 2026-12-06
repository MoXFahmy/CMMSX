import { defaultReturnHours } from '@/lib/toolHours';

/**
 * Tools on the phone (0.41.0): what a checkout and a return send, when a return asks for hours, which units a job can check out, and which a technician
 * may fit. Pure, so the queue and the screens share one set of rules (tools.test.ts). The server's TechActions has the last word on every one.
 */

/** The id a checkout still waiting on the phone is shown under (overlay.ts); the server doesn't know it. */
export const QUEUED_PREFIX = 'queued-';
export const isQueuedId = (id?: string | null): boolean => !!id && id.startsWith(QUEUED_PREFIX);

/** The most characters of notes the server keeps on a checkout or a return. */
export const TOOL_NOTES_MAX = 300;
/** Notes as sent: trimmed, cut to the server's limit, and nothing when blank. */
export const toolNotes = (text?: string | null): string | null => text?.trim().slice(0, TOOL_NOTES_MAX).trimEnd() || null;

/** A checkout: the unit, the job it is for and when it is due back (left out = the end of today, the server's default). */
export function checkoutPayload(unitId: string, workOrderId?: string, dueBackAt?: string, notes?: string | null) {
  const n = toolNotes(notes);
  return { unitId, ...(workOrderId ? { workOrderId } : {}), ...(dueBackAt ? { dueBackAt } : {}), ...(n ? { notes: n } : {}) };
}

/**
 * A return. A checkout made on this phone that has not synced has no id the server knows, so it goes by its unit (the server then takes only an open
 * checkout this person made); one the server knows goes by its id. Hours are sent only when there are some to send.
 */
export function returnPayload(row: { checkoutId?: string | null; unitId: string }, hours?: number, notes?: string | null) {
  const n = toolNotes(notes);
  return { ...(row.checkoutId && !isQueuedId(row.checkoutId) ? { checkoutId: row.checkoutId } : {}), unitId: row.unitId,
    ...(hours !== undefined ? { hours } : {}), ...(n ? { notes: n } : {}) };
}

/** Hours are asked only for a checkout to a job: that is what is charged. A tool held by a person alone comes back with none. */
export const needsHours = (row: { workOrderId?: string | null }): boolean => !!row.workOrderId;

/** The hours a return starts with: the server's rule, in the organization's zone. The web's return dialog uses the same function. */
export const defaultHours = defaultReturnHours;

/** Past its due back time. A tool with no due back time (a checkout still waiting on the phone) is not yet. */
export function isOverdue(row: { dueBackAt?: string | null }, now: Date | string): boolean {
  return !!row.dueBackAt && new Date(row.dueBackAt).getTime() < new Date(now).getTime();
}

/** The organization's zone when known (online), else the last one this phone saw, else the phone's own. */
export const resolveZone = (known: string | null | undefined, remembered: string | null | undefined, browser: string): string => known || remembered || browser;

type CribUnit = { partId: string; storeId: string; outTo?: string | null; isTool?: boolean };

/** The units of a planned part that are in the crib now (not out to anyone), at the line's store or, with none named, at any. */
export function pickUnits<T extends CribUnit>(units: T[], partId: string, storeId?: string | null): T[] {
  return units.filter((u) => u.partId === partId && u.isTool && !u.outTo && (!storeId || u.storeId === storeId));
}

/** F7: the units a technician may fit to an asset. A tool is checked out, never fitted, and the server refuses it, so the picker doesn't offer it. */
export const fitCandidates = <T extends { isTool?: boolean }>(units: T[]): T[] => units.filter((u) => !u.isTool);
