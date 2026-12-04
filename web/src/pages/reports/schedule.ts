import { del, get, post, put } from '@/api/client';

/** Scheduled report e-mails (0.36.0): a saved report or a dashboard sent on a schedule, at an hour of the organization's day. */
export type Frequency = 'Daily' | 'Weekly' | 'Monthly';
export type Weekday = 'Monday' | 'Tuesday' | 'Wednesday' | 'Thursday' | 'Friday' | 'Saturday' | 'Sunday';
export const WEEKDAYS: Weekday[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
export const FREQUENCIES: Frequency[] = ['Daily', 'Weekly', 'Monthly'];
/** The server's limits: up to 50 people, a day of the month every month has. */
export const MAX_RECIPIENTS = 50;
export const LAST_DAY_OF_MONTH = 28;

export type Person = { id: string; name: string };

export type ScheduleTiming = { frequency: Frequency; dayOfWeek: Weekday | null; dayOfMonth: number | null; hour: number };

export type ScheduleInput = ScheduleTiming & { savedReportId: string | null; dashboardId: string | null; recipientUserIds: string[]; active: boolean };

export type Schedule = ScheduleInput & {
  id: string; targetName: string | null; recipients: Person[]; ownerUserId: string; ownerName: string | null; mine: boolean;
  nextRunAt: string; lastRunAt: string | null; lastResult: string | null; timeZone: string;
};

export const listSchedules = () => get<Schedule[]>('/report-schedules');
export const schedulePeople = () => get<Person[]>('/report-schedules/people');
export const createSchedule = (input: ScheduleInput) => post<{ id: string }>('/report-schedules', input);
export const updateSchedule = (id: string, input: ScheduleInput) => put<{ id: string }>(`/report-schedules/${id}`, input);
export const deleteSchedule = (id: string) => del(`/report-schedules/${id}`);
export const sendScheduleNow = (id: string) => post<{ sent: boolean }>(`/report-schedules/${id}/send-now`);

/** What a new schedule starts as: every Monday at 07:00, to nobody yet. */
export function emptySchedule(): ScheduleInput {
  return { savedReportId: null, dashboardId: null, frequency: 'Weekly', dayOfWeek: 'Monday', dayOfMonth: 1, hour: 7, recipientUserIds: [], active: true };
}

/** A schedule as the server keeps it, to send back (a pause sends everything else as it is). */
export function toInput(s: Schedule): ScheduleInput {
  return { savedReportId: s.savedReportId, dashboardId: s.dashboardId, frequency: s.frequency, dayOfWeek: s.dayOfWeek, dayOfMonth: s.dayOfMonth, hour: s.hour,
    recipientUserIds: s.recipientUserIds, active: s.active };
}

type Translate = (key: string, vars?: Record<string, string | number>) => string;

/** "07:00": an hour of the day as the dialog and the list write it. */
export const hourText = (hour: number) => `${String(hour).padStart(2, '0')}:00`;

/** When a schedule sends, in words: "Every Monday at 07:00". */
export function describe(s: ScheduleTiming, t: Translate): string {
  const at = hourText(s.hour);
  if (s.frequency === 'Daily') return t('rep.schedule.everyDay', { at });
  if (s.frequency === 'Weekly') return t('rep.schedule.everyWeek', { day: s.dayOfWeek ? t(`pm.days.${s.dayOfWeek}`) : '…', at });
  return t('rep.schedule.everyMonth', { day: s.dayOfMonth ?? '…', at });
}

/** The recipient picker's choices: each person once, by name. */
export function recipientOptions(people: Person[]): { value: string; label: string }[] {
  const byId = new Map(people.map((p) => [p.id, p]));
  return [...byId.values()].sort((a, b) => a.name.localeCompare(b.name)).map((p) => ({ value: p.id, label: p.name }));
}

/** The chosen people who still have an account (someone who left drops out of the picker), each once. */
export function keepKnown(ids: string[], people: Person[]): string[] {
  const known = new Set(people.map((p) => p.id));
  return [...new Set(ids)].filter((id) => known.has(id));
}

/** The first thing the dialog must fix before saving (a translation key), or null. The server checks the same, and who may see what. */
export function scheduleProblem(s: ScheduleInput): string | null {
  const people = new Set(s.recipientUserIds).size;
  if (people === 0) return 'rep.schedule.needRecipients';
  if (people > MAX_RECIPIENTS) return 'rep.schedule.tooMany';
  if (s.frequency === 'Weekly' && !s.dayOfWeek) return 'rep.schedule.chooseDay';
  if (s.frequency === 'Monthly' && !(s.dayOfMonth !== null && Number.isInteger(s.dayOfMonth) && s.dayOfMonth >= 1 && s.dayOfMonth <= LAST_DAY_OF_MONTH)) return 'rep.schedule.chooseDay';
  if (!Number.isInteger(s.hour) || s.hour < 0 || s.hour > 23) return 'rep.schedule.chooseHour';
  return null;
}

/** A run in the organization's time zone, as the list shows the next and the last ("7 Dec 2026, 07:00"); a dash for a run that never happened. */
export function runText(iso: string | null, timeZone: string, locale: string): string {
  if (!iso) return '—';
  try {
    return new Intl.DateTimeFormat(locale, { timeZone, day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(new Date(iso));
  } catch {
    return new Date(iso).toLocaleString(locale);
  }
}
