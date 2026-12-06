import dayjs from 'dayjs';
import { describe, expect, it } from 'vitest';
import { groupOf, inChip } from './groups';

/** 0.42.0 (C10): the list's groups and the map's chips, on the phone's own day. */
const now = dayjs('2026-12-06T10:00:00');
const due = (dueDate: string | null) => ({ dueDate });

describe('the jobs list groups', () => {
  it('groups by the phone\'s day: yesterday overdue, today, the next 7 days, then later', () => {
    expect(groupOf(due('2026-12-05'), now)).toBe('overdue');
    expect(groupOf(due('2026-12-06'), now)).toBe('today');
    expect(groupOf(due('2026-12-06T23:30:00'), now)).toBe('today');
    expect(groupOf(due('2026-12-13'), now)).toBe('week'); // + 7 days
    expect(groupOf(due('2026-12-14'), now)).toBe('later'); // + 8 days
  });

  it('puts a job without a due date with the later ones', () => {
    expect(groupOf(due(null), now)).toBe('later');
    expect(groupOf({}, now)).toBe('later');
  });
});

describe('the map chips', () => {
  const jobs = { overdue: due('2026-12-01'), today: due('2026-12-06'), week: due('2026-12-10'), later: due('2027-01-20'), none: due(null) };
  const shown = (chip: 'today' | 'week' | 'all') => Object.entries(jobs).filter(([, j]) => inChip(j, chip, now)).map(([k]) => k);

  it('Today is the list\'s overdue and today groups', () => {
    expect(shown('today')).toEqual(['overdue', 'today']);
  });

  it('This week adds the next 7 days', () => {
    expect(shown('week')).toEqual(['overdue', 'today', 'week']);
  });

  it('All my jobs is every job', () => {
    expect(shown('all')).toEqual(['overdue', 'today', 'week', 'later', 'none']);
  });
});
