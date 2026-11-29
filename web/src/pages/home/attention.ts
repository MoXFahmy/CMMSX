import type { Dashboard, WorkOrderStatus, WorkPriority } from '@/api/types';

export type AttentionItem = {
  id: string; number: string; title: string; assetNumber?: string | null;
  late: boolean; daysLate: number; priority: WorkPriority; status: WorkOrderStatus;
};

const RANK: Record<WorkPriority, number> = { Urgent: 0, High: 1, Medium: 2, Low: 3 };

/** A "YYYY-MM-DD" date (or the date part of a date-time) as a day number, so day counts ignore clock changes. */
const dayNumber = (d: string) => {
  const [y, m, day] = d.slice(0, 10).split('-').map(Number);
  return Math.floor(Date.UTC(y, m - 1, day) / 86_400_000);
};

/**
 * The "Needs attention" list: the dashboard's urgent work, late work first (most days late first), then by priority
 * (Urgent first), then by the earlier due date. `today` is a "YYYY-MM-DD" date; `daysLate` is whole days past the due date
 * (0 when the work is not late or has no due date).
 */
export function attentionItems(urgent: Dashboard['work']['urgent'], today: string): AttentionItem[] {
  const now = dayNumber(today);
  return urgent
    .map((w) => {
      const daysLate = w.dueDate ? Math.max(0, now - dayNumber(w.dueDate)) : 0;
      return { id: w.id, number: w.number, title: w.title, assetNumber: w.assetNumber, late: daysLate > 0, daysLate, priority: w.priority, status: w.status, due: w.dueDate?.slice(0, 10) };
    })
    .sort((a, b) => b.daysLate - a.daysLate
      || RANK[a.priority] - RANK[b.priority]
      || (a.due ?? '9999').localeCompare(b.due ?? '9999')
      || a.number.localeCompare(b.number))
    .map(({ due: _due, ...item }) => item);
}
