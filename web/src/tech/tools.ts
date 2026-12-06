import { defaultReturnHours } from '@/lib/toolHours';
import type { TechBundle } from './types';

/**
 * Tools on the phone (0.41.0): what a checkout and a return send, when a return asks for hours, which units a job can check out, and which a technician
 * may fit. Pure, so the queue and the screens share one set of rules (tools.test.ts). The server's TechActions has the last word on every one.
 */

/** The id a checkout still waiting on the phone is shown under (overlay.ts); the server doesn't know it. */
export const QUEUED_PREFIX = 'queued-';
export const isQueuedId = (id?: string | null): boolean => !!id && id.startsWith(QUEUED_PREFIX);

/** A checkout: the unit, the job it is for and when it is due back (left out = the end of today, the server's default). The phone has no notes field. */
export function checkoutPayload(unitId: string, workOrderId?: string, dueBackAt?: string) {
  return { unitId, ...(workOrderId ? { workOrderId } : {}), ...(dueBackAt ? { dueBackAt } : {}) };
}

/**
 * A return. A checkout made on this phone that has not synced has no id the server knows, so it goes by its unit (the server then takes only an open
 * checkout this person made); one the server knows goes by its id. Hours are sent only when there are some to send.
 */
export function returnPayload(row: { checkoutId?: string | null; unitId: string }, hours?: number) {
  return { ...(row.checkoutId && !isQueuedId(row.checkoutId) ? { checkoutId: row.checkoutId } : {}), unitId: row.unitId, ...(hours !== undefined ? { hours } : {}) };
}

/** Hours are asked only for a checkout to a job: that is what is charged. A tool held by a person alone comes back with none. */
export const needsHours = (row: { workOrderId?: string | null }): boolean => !!row.workOrderId;

/** The hours a return starts with: the server's rule, in the organization's zone. The web's return dialog uses the same function. */
export const defaultHours = defaultReturnHours;

/**
 * Whether the return form's hours can't be sent: on a job checkout they must be given, from 0 to the time out (`max`), in quarter hours (the server's
 * step), so nothing queued offline is refused at sync for its hours. A return with no job asks for none.
 */
export function returnHoursBad(asks: boolean, hours: number | string, max: number): boolean {
  if (!asks) return false;
  if (hours === '' || !Number.isFinite(Number(hours))) return true;
  const h = Number(hours);
  return h < 0 || h > max || Math.abs(h * 4 - Math.round(h * 4)) > 1e-9;
}

/** The phone home screen's My tools button: for someone who may check tools out, once they hold one or a job of theirs has tools planned or out. */
export const showMyTools = (bundle: Pick<TechBundle, 'can' | 'myTools' | 'jobs'> | null | undefined): boolean =>
  !!bundle?.can?.tools && ((bundle.myTools?.length ?? 0) > 0 || (bundle.jobs ?? []).some((j) => (j.tools?.planned.length ?? 0) > 0 || (j.tools?.out.length ?? 0) > 0));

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
