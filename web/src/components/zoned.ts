import { useAuthOptional } from '@/auth/AuthContext';
import { dateLocale } from '@/language';
import { fmtDateTimeIn } from '@/operator/certificate';
import { offsetMs } from './accessWindows';

/**
 * Times in the organization's own time zone (settings.timeZone), whatever zone the reader's browser is in: a permit's "valid until 14:00" must read
 * the same on the screen, on paper and in the box the issuer types it into. An empty or unknown zone falls back to the browser's own.
 */

/** A moment as day and time in <zone>. */
export const fmtZoned = (v: string | null | undefined, zone: string | undefined, locale: string = dateLocale()) => fmtDateTimeIn(v, zone, locale);

/** The formatter for the signed-in organization's zone (use inside the app, where the reader is signed in). */
export function useOrgTime(): { zone: string | undefined; at: (v: string | null | undefined) => string } {
  const zone = useAuthOptional()?.me?.tenant.settings.timeZone || undefined;
  return { zone, at: (v) => fmtZoned(v, zone) };
}

const PICKER = /^(\d{4})-(\d{2})-(\d{2})[ T](\d{2}):(\d{2})(?::(\d{2}))?/;

/** A stored ISO time as the "YYYY-MM-DD HH:mm:ss" wall clock of <zone> that a date-time picker holds. */
export function toZonedPicker(iso: string | null | undefined, zone: string | undefined): string | null {
  if (!iso) return null;
  const t = new Date(iso).getTime();
  if (Number.isNaN(t)) return null;
  let shift = 0;
  try { shift = zone ? offsetMs(t, zone) : -new Date(t).getTimezoneOffset() * 60000; } catch { shift = -new Date(t).getTimezoneOffset() * 60000; }
  return new Date(t + shift).toISOString().slice(0, 19).replace('T', ' ');
}

/** What the picker holds (a wall clock in <zone>) as the ISO instant to send; null for nothing chosen. */
export function zonedPickerToIso(value: string | null | undefined, zone: string | undefined): string | null {
  if (!value) return null;
  const m = PICKER.exec(value);
  if (!m) return null;
  const wall = Date.UTC(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +(m[6] ?? 0));
  try {
    if (!zone) throw new Error('browser zone');
    return new Date(wall - offsetMs(wall - offsetMs(wall, zone), zone)).toISOString();
  } catch {
    return new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +(m[6] ?? 0)).toISOString(); // the reader's own zone
  }
}

/** The moment <instant> as a local Date whose clock shows <zone>'s wall clock, for a picker's min and max (the picker compares plain wall clocks). */
export function wallClockDate(instant: Date, zone: string | undefined): Date {
  const w = toZonedPicker(instant.toISOString(), zone)!;
  const m = PICKER.exec(w)!;
  return new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +(m[6] ?? 0));
}
