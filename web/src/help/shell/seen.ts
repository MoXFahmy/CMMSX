import { newer } from './version';

export { newer };

/** The newest What's new version the person has seen (the dot), and the guides they have read (the ticks); nothing is kept on the server. */
export const SEEN_KEY = 'cmx.help.seen';
export const READ_KEY = 'cmx.help.read';
/** The window event that callers of markSeen dispatch, so every dot re-reads. */
export const SEEN_EVENT = 'cmx-help-seen';
/** The most read guides kept; the oldest go first. */
export const READ_LIMIT = 500;

/** localStorage's two calls, or a fake in tests. Every use is in try/catch: private mode can throw. */
export type HelpStore = Pick<Storage, 'getItem' | 'setItem'>;

/** True while `latest` (the newest What's new version, '' when there is none) is newer than the one seen. */
export function isUnseen(latest: string, s: HelpStore): boolean {
  if (!latest) return false;
  try {
    return newer(latest, s.getItem(SEEN_KEY) ?? '');
  } catch {
    return false;
  }
}

/** Remembers `version` as seen; never moves back (another tab may have seen a newer one). */
export function markSeen(version: string, s: HelpStore): void {
  try {
    if (newer(version, s.getItem(SEEN_KEY) ?? '')) s.setItem(SEEN_KEY, version);
  } catch { /* private mode: the dot stays */ }
}

/** The read guide ids, oldest first; none when the value is missing or broken. */
export function readIds(s: HelpStore): string[] {
  try {
    const v: unknown = JSON.parse(s.getItem(READ_KEY) ?? '[]');
    return Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : [];
  } catch {
    return [];
  }
}

/** Adds `id` as the newest read guide (once), keeping at most READ_LIMIT. */
export function markRead(id: string, s: HelpStore): void {
  const ids = [...readIds(s).filter((x) => x !== id), id].slice(-READ_LIMIT);
  try {
    s.setItem(READ_KEY, JSON.stringify(ids));
  } catch { /* private mode: no tick */ }
}
