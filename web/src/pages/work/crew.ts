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

/** The body of `POST /work-orders/{id}/labor/crew`: the same hours for each person ticked, who is paid at their own rate. */
export const crewBody = (v: { workDate: Date | null; hours: number | ''; overtimeHours: number | ''; notes: string; rows: string[] }) => ({
  workDate: toIsoDate(v.workDate), hours: v.hours || 0, overtimeHours: v.overtimeHours || 0, notes: v.notes.trim() || null, rows: v.rows.map((employeeId) => ({ employeeId })),
});
