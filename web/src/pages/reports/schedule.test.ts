import { describe as group, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { describe, emptySchedule, hourText, keepKnown, recipientOptions, runText, scheduleProblem, type Person } from './schedule';

type Vars = Record<string, string | number>;
/** i18next's t over a locale file: dotted keys, {{name}} filled in. */
const say = (l: unknown) => (key: string, vars?: Vars) => {
  const text = key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown>)?.[k], l);
  if (typeof text !== 'string') throw new Error(`missing ${key}`);
  return text.replace(/{{(\w+)}}/g, (_, v: string) => String(vars?.[v] ?? ''));
};

group('describe', () => {
  it('reads a weekly schedule', () => {
    expect(describe({ frequency: 'Weekly', dayOfWeek: 'Monday', dayOfMonth: null, hour: 7 }, say(en))).toBe('Every Monday at 07:00');
  });

  it('reads daily and monthly schedules', () => {
    expect(describe({ frequency: 'Daily', dayOfWeek: null, dayOfMonth: null, hour: 18 }, say(en))).toBe('Every day at 18:00');
    expect(describe({ frequency: 'Monthly', dayOfWeek: null, dayOfMonth: 28, hour: 0 }, say(en))).toBe('On day 28 of every month at 00:00');
  });

  it('speaks Arabic', () => {
    const text = describe({ frequency: 'Weekly', dayOfWeek: 'Monday', dayOfMonth: null, hour: 7 }, say(ar));
    expect(text).toContain('الاثنين');
    expect(text).toContain('07:00');
  });

  it('writes hours with two digits', () => {
    expect(hourText(0)).toBe('00:00');
    expect(hourText(23)).toBe('23:00');
  });
});

group('recipient picker', () => {
  const people: Person[] = [{ id: 'b', name: 'Mona' }, { id: 'a', name: 'Ahmed' }, { id: 'b', name: 'Mona' }];

  it('offers each person with an account once, by name', () => {
    expect(recipientOptions(people)).toEqual([{ value: 'a', label: 'Ahmed' }, { value: 'b', label: 'Mona' }]);
  });

  it('drops chosen people who no longer have an account', () => {
    expect(keepKnown(['a', 'gone', 'b', 'a'], people)).toEqual(['a', 'b']);
  });
});

group('scheduleProblem', () => {
  it('needs one to fifty people', () => {
    expect(scheduleProblem({ ...emptySchedule(), recipientUserIds: [] })).toBe('rep.schedule.needRecipients');
    expect(scheduleProblem({ ...emptySchedule(), recipientUserIds: Array.from({ length: 51 }, (_, i) => `u${i}`) })).toBe('rep.schedule.tooMany');
    expect(scheduleProblem({ ...emptySchedule(), recipientUserIds: ['u1'] })).toBeNull();
  });

  it('needs the day of a weekly or monthly schedule', () => {
    expect(scheduleProblem({ ...emptySchedule(), frequency: 'Weekly', dayOfWeek: null, recipientUserIds: ['u1'] })).toBe('rep.schedule.chooseDay');
    expect(scheduleProblem({ ...emptySchedule(), frequency: 'Monthly', dayOfMonth: 29, recipientUserIds: ['u1'] })).toBe('rep.schedule.chooseDay');
  });

  it('has every text in both languages', () => {
    for (const key of ['rep.schedule.needRecipients', 'rep.schedule.tooMany', 'rep.schedule.chooseDay', 'rep.schedule.title', 'rep.schedule.sendByEmail',
      'email.events.report_scheduled.label', 'email.events.report_scheduled.description']) {
      expect(say(en)(key)).not.toBe('');
      expect(say(ar)(key)).not.toBe(say(en)(key));
    }
  });
});

group('runText', () => {
  it('writes a run in the organization\'s time zone, and a dash when it never ran', () => {
    // 05:00 UTC on Monday 7 December 2026 is 07:00 in Cairo.
    expect(runText('2026-12-07T05:00:00Z', 'Africa/Cairo', 'en-GB')).toContain('07:00');
    expect(runText('2026-12-07T05:00:00Z', 'Africa/Cairo', 'en-GB')).toContain('7 Dec 2026');
    expect(runText(null, 'Africa/Cairo', 'en-GB')).toBe('—');
  });

  it('has the last run heading in both languages', () => {
    expect(say(en)('rep.schedule.lastRun')).not.toBe(say(ar)('rep.schedule.lastRun'));
  });
});
