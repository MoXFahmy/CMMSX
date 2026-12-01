/**
 * Session limits (0.30.0, design §6.7): the choices on Settings › Security › Sessions, and the sign-in page's message when a limit ended a
 * sign-in. Pure and without the DOM, so they are tested on their own. The server accepts only these values.
 */

/** Minutes without use before a browser sign-in ends; `null` is today's behaviour (12 hours). */
export const IDLE_MINUTES = [15, 30, 60, 120, 240, 480, 720] as const;

/** Hours a browser sign-in may last in all, counted from sign-in; `null` is no maximum (today's behaviour). */
export const MAX_HOURS = [8, 12, 24, 72, 168, 720] as const;

export type SessionsRule = { idleMinutes: number | null; maxSessionHours: number | null };

export const NO_SESSION_LIMITS: SessionsRule = { idleMinutes: null, maxSessionHours: null };

/** A length as a count of one unit, for the plural keys under `session.dur`. */
export type Duration = { key: 'session.dur.minutes' | 'session.dur.hours' | 'session.dur.days'; count: number };

/** 15 → 15 minutes, 60 → 1 hour, 480 → 8 hours, 4320 → 3 days: the largest unit that counts it in whole numbers (days only from 24 hours). */
export function durationOf(minutes: number): Duration {
  if (minutes >= 1440 && minutes % 1440 === 0) return { key: 'session.dur.days', count: minutes / 1440 };
  if (minutes >= 60 && minutes % 60 === 0) return { key: 'session.dur.hours', count: minutes / 60 };
  return { key: 'session.dur.minutes', count: minutes };
}

export type EndedKind = 'idle' | 'max';

/** The sign-in page's message key, and the length it names (none when the server didn't say). */
export function endedMessage(kind: EndedKind, minutes?: number | null): { key: string; duration: Duration | null } {
  const known = typeof minutes === 'number' && Number.isFinite(minutes) && minutes > 0;
  const base = kind === 'idle' ? 'session.endedIdle' : 'session.endedMax';
  return known ? { key: base, duration: durationOf(minutes) } : { key: `${base}Any`, duration: null };
}

type Translate = (key: string, values?: Record<string, unknown>) => string;

/** The message as shown: "You were signed out after 30 minutes without use." */
export function endedText(t: Translate, kind: EndedKind, minutes?: number | null): string {
  const m = endedMessage(kind, minutes);
  return t(m.key, m.duration ? { duration: t(m.duration.key, { count: m.duration.count }) } : undefined);
}

/** The option's text key for the idle (minutes) and maximum (hours) choices. */
export const idleLabel = (minutes: number | null): Duration | null => (minutes === null ? null : durationOf(minutes));
export const maxLabel = (hours: number | null): Duration | null => (hours === null ? null : durationOf(hours * 60));

/** Set when a signed-in request was refused because a session limit ended the sign-in; the sign-in page then says why (read once). */
export const SESSION_ENDED_FLAG = 'cmx.sessionEnded';

/**
 * A request a timer makes, not the person (0.30.0, R49): still checked against the session's limits and revocation, but never counted as use,
 * so an open tab that only polls goes idle like any other. Trusting it is safe: it can only make a session end sooner.
 */
export const BACKGROUND_HEADER = 'X-Background';
export const backgroundHeaders = (background: boolean): Record<string, string> => (background ? { [BACKGROUND_HEADER]: '1' } : {});

export const ENDED_HEADER = 'X-Session-Ended';
export const LIMIT_HEADER = 'X-Session-Limit';

/**
 * The kind and limit a response's headers name, or null when the sign-in didn't end because of a limit. Read on ANY response (R78): the server
 * only ends a session on a call that needs the sign-in (a 401), but whichever response says so first is enough to tell the person why.
 */
export function endedFrom(headers: { get(name: string): string | null }): { kind: EndedKind; minutes: number | null } | null {
  const kind = headers.get(ENDED_HEADER);
  if (kind !== 'idle' && kind !== 'max') return null;
  const n = Number(headers.get(LIMIT_HEADER));
  return { kind, minutes: Number.isFinite(n) && n > 0 ? n : null };
}

/** Remembers, for the sign-in page, that a limit ended the sign-in. */
export function markSessionEnded(kind: EndedKind, minutes: number | null) {
  try { sessionStorage.setItem(SESSION_ENDED_FLAG, JSON.stringify({ kind, minutes })); } catch { /* storage off: the person still lands on the sign-in page */ }
}

/** The remembered reason, once. */
export function takeSessionEnded(): { kind: EndedKind; minutes: number | null } | null {
  try {
    const raw = sessionStorage.getItem(SESSION_ENDED_FLAG);
    sessionStorage.removeItem(SESSION_ENDED_FLAG);
    const v = raw ? (JSON.parse(raw) as { kind?: string; minutes?: unknown }) : null;
    return v && (v.kind === 'idle' || v.kind === 'max') ? { kind: v.kind, minutes: typeof v.minutes === 'number' ? v.minutes : null } : null;
  } catch { return null; }
}
