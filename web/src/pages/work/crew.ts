import type { WorkOrderDetail } from '@/api/types';
import { toIsoDate } from '@/components/utils';

/**
 * The people on a job's crew who can be named: its assignees and the members of its team, each once, assignees first. A team member the employee lookup
 * does not name (another site's, or no longer active) is left out rather than shown as an id: the crew is what the screen can name, and the server
 * refuses anyone not on the crew.
 */
export function crewPeople(w: Pick<WorkOrderDetail, 'assignees'>, teamMemberIds: string[], names: Map<string, string>): { id: string; name: string }[] {
  const assigned = new Map(w.assignees.map((a) => [a.employeeId, a.fullName]));
  const ids = [...new Set([...assigned.keys(), ...teamMemberIds])];
  return ids.flatMap((id) => { const name = assigned.get(id) ?? names.get(id); return name ? [{ id, name }] : []; });
}

/** A ticked person's own hours and overtime: blank uses the shared value. */
export type OwnHours = { hours: number | ''; overtimeHours: number | '' };
export type CrewValues = { workDate: Date | null; hours: number | ''; overtimeHours: number | ''; notes: string; rows: string[]; own?: Record<string, OwnHours> };

/**
 * The body of `POST /work-orders/{id}/labor/crew`: the shared hours for each person ticked, who is paid at their own rate. A person whose own hours or
 * overtime differ from the shared ones sends that value on their row (the server uses the row's value, else the shared one); the others send only who they are.
 */
export const crewBody = (v: CrewValues) => {
  const hours = v.hours || 0, overtimeHours = v.overtimeHours || 0;
  const differs = (own: number | '' | undefined, shared: number) => (own === '' || own === undefined || own === shared ? undefined : own);
  return {
    workDate: toIsoDate(v.workDate), hours, overtimeHours, notes: v.notes.trim() || null,
    rows: v.rows.map((employeeId) => {
      const own = v.own?.[employeeId];
      const h = differs(own?.hours, hours), o = differs(own?.overtimeHours, overtimeHours);
      return { employeeId, ...(h !== undefined ? { hours: h } : {}), ...(o !== undefined ? { overtimeHours: o } : {}) };
    }),
  };
};

/**
 * The refusals of rows that sent their own hours (`rows[i].hours`, i in the order sent) as the form fields of those people's rows (`own.<id>.hours`).
 * Errors on other fields are left as they are.
 */
export function crewRowErrors(errors: Record<string, string>, sent: string[]): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [key, message] of Object.entries(errors)) {
    const m = /^rows\[(\d+)\]\.(hours|overtimeHours)$/.exec(key);
    const id = m ? sent[Number(m[1])] : undefined;
    if (m && id) out[`own.${id}.${m[2]}`] = message;
  }
  return out;
}
