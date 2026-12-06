/** 0.42.0: Phones and devices, the pure rules. */

export type SyncLevel = 'ok' | 'amber' | 'red';

const DAY = 86_400_000;

/** How stale a device's last sync is: under a day is fine, 1 to 3 whole days amber, 4 or more red; never synced is red (days 0, the row says "Never"). */
export function syncHealth(lastSyncAt: string | null | undefined, now: number): { level: SyncLevel; days: number } {
  if (!lastSyncAt) return { level: 'red', days: 0 };
  const at = Date.parse(lastSyncAt);
  if (Number.isNaN(at)) return { level: 'red', days: 0 };
  const days = Math.max(0, Math.floor((now - at) / DAY));
  return { level: days >= 4 ? 'red' : days >= 1 ? 'amber' : 'ok', days };
}

/** Changes waiting on the phone: amber while there are any. */
export function waitingLevel(pending: number | null | undefined): 'none' | 'amber' {
  return (pending ?? 0) > 0 ? 'amber' : 'none';
}

/** The 0.42.0 phone app can use GPS; an older one can't. A browser has no app version and is fine. */
export function gpsCapable(appVersion: string | null | undefined): boolean {
  if (!appVersion) return true;
  const parts = appVersion.split('.').map((p) => parseInt(p, 10));
  if (parts.some((p) => Number.isNaN(p))) return true;
  const [a = 0, b = 0] = parts;
  return a > 0 || b >= 42;
}

/** The full moment ("06/12/2026, 09:12:30") in the organization's zone, for the hover on a relative time; an unknown zone reads in the browser's own. */
export function fullTime(at: string, zone: string | undefined, locale: string): string {
  const options: Intl.DateTimeFormatOptions = { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' };
  try { return new Intl.DateTimeFormat(locale, { ...options, timeZone: zone }).format(new Date(at)); }
  catch { return new Intl.DateTimeFormat(locale, options).format(new Date(at)); }
}
