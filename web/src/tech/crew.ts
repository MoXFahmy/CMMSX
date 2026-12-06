import type { TechBundle, TechJob } from './types';

/**
 * Crew hours on the phone (0.41.0): the lead (or anyone who may log for others) enters one set of hours for the job's crew, edits a person if needed, and the
 * phone queues one labor.add for each person, so each is sent once and refused on its own. The server's labor.add has the last word.
 */

export type CrewRow = { employeeId: string; name: string; hours: number; overtimeHours: number };

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** A row for each person of the job's crew with the same hours. A member the bundle can't name is left out: the screen never shows an id. */
export function crewRows(job: TechJob, hours: number, overtime: number): CrewRow[] {
  return (job.crew ?? [])
    .filter((c) => !!c.name && c.name.trim() !== '' && !GUID.test(c.name.trim()))
    .map((c) => ({ employeeId: c.employeeId, name: c.name, hours, overtimeHours: overtime }));
}

/** May this person log hours for the job's crew: with the log-for-others right, or as the lead of the job's team. */
export function mayLogCrew(bundle: Pick<TechBundle, 'employeeId' | 'can'> | undefined | null, job: Pick<TechJob, 'crewLeadId'>): boolean {
  if (!bundle) return false;
  if (bundle.can?.logCrew === false) return false;
  return !!bundle.can?.logForOthers || (!!job.crewLeadId && job.crewLeadId === bundle.employeeId);
}

export type LaborPayload = { workDate: string; hours: number; overtimeHours: number; notes: string | null; employeeId?: string };

/** One labor.add payload for each ticked person, in the crew's order; my own hours carry no person, as before. */
export function crewChanges(rows: CrewRow[], ticked: ReadonlySet<string>, shared: { workDate: string; notes: string | null }, me?: string): LaborPayload[] {
  return rows.filter((r) => ticked.has(r.employeeId)).map((r) => ({
    workDate: shared.workDate, hours: r.hours, overtimeHours: r.overtimeHours, notes: shared.notes, ...(r.employeeId !== me ? { employeeId: r.employeeId } : {}) }));
}

/** A row's hours are fine to send: more than nothing, and a day at most (as one person's hours are). */
export const crewRowOk = (r: Pick<CrewRow, 'hours' | 'overtimeHours'>): boolean => {
  const total = r.hours + r.overtimeHours;
  return r.hours >= 0 && r.overtimeHours >= 0 && total > 0 && total <= 24;
};
