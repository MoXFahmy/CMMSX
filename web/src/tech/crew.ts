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

/** A row edited by hand on the whole-crew screen: its own hours or overtime, as typed (blank counts as nothing). */
export type CrewEdit = { hours?: number | string; overtime?: number | string };

/**
 * The whole-crew screen's state as it will be sent: each crew row following the shared hours until edited by hand, who is ticked (everyone but those
 * unticked), and whether it can be saved (someone ticked, every ticked row's hours fine).
 */
export function wholeCrew(job: TechJob, hours: number, overtime: number, edits: Record<string, CrewEdit>, unticked: ReadonlySet<string>) {
  const rows = crewRows(job, hours, overtime).map((r) => {
    const e = edits[r.employeeId];
    return { ...r, hours: e?.hours !== undefined ? Number(e.hours || 0) : r.hours, overtimeHours: e?.overtime !== undefined ? Number(e.overtime || 0) : r.overtimeHours };
  });
  const ticked = new Set(rows.filter((r) => !unticked.has(r.employeeId)).map((r) => r.employeeId));
  return { rows, ticked, ok: ticked.size > 0 && rows.filter((r) => ticked.has(r.employeeId)).every(crewRowOk) };
}
