import dayjs, { type Dayjs } from 'dayjs';

/**
 * The jobs list's groups and the map's chips (0.42.0, C10), on the phone's own day: overdue, today, the next 7 days, then the rest (later or
 * no due date). The map's Today is the list's overdue and today groups; This week adds the next 7 days; All my jobs is every job.
 */
export type Group = 'overdue' | 'today' | 'week' | 'later';
export type Chip = 'today' | 'week' | 'all';

export function groupOf(j: { dueDate?: string | null }, now: Dayjs = dayjs()): Group {
  if (!j.dueDate) return 'later';
  const d = dayjs(j.dueDate).startOf('day');
  const today = now.startOf('day');
  if (d.isBefore(today)) return 'overdue';
  if (d.isSame(today)) return 'today';
  return d.isBefore(today.add(8, 'day')) ? 'week' : 'later';
}

const CHIP_GROUPS: Record<Chip, Group[]> = { today: ['overdue', 'today'], week: ['overdue', 'today', 'week'], all: ['overdue', 'today', 'week', 'later'] };

/** Whether a job shows under a map chip. */
export const inChip = (j: { dueDate?: string | null }, chip: Chip, now: Dayjs = dayjs()): boolean => CHIP_GROUPS[chip].includes(groupOf(j, now));
