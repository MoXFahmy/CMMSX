import type { Lang } from '../types';

/** How many help pictures the phone keeps for one language, and their size (Exact values "Phone pictures and the badge"). */
export type OfflineState = { have: number; total: number; bytes: number };

/** The localStorage key of one language's picture count: `cmx.help.offline.<lang>`. */
export const offlineKey = (lang: Lang) => `cmx.help.offline.${lang}`;
/** The window event dispatched after the pictures were brought up to date, so an open Sync page re-reads the count. */
export const OFFLINE_EVENT = 'cmx-help-offline';

/** True while the browser asks to save data (`navigator.connection.saveData`, Chrome on Android): no pictures are downloaded then. */
export const saveDataOn = (nav: unknown): boolean => (nav as { connection?: { saveData?: unknown } } | undefined)?.connection?.saveData === true;

const count = (v: unknown) => typeof v === 'number' && Number.isFinite(v) && v >= 0;

/**
 * The picture count the last picture download left for `lang` (help/tech/offline.ts writes it), or null when there is none yet or it is
 * broken. In the first load because the Sync page shows it; `storage` is localStorage, or a fake in tests, read in an effect.
 */
export function offlineState(lang: Lang, storage: Pick<Storage, 'getItem'>): OfflineState | null {
  try {
    const v: unknown = JSON.parse(storage.getItem(offlineKey(lang)) ?? 'null');
    if (typeof v !== 'object' || v === null) return null;
    const { have, total, bytes } = v as Record<string, unknown>;
    return count(have) && count(total) && count(bytes) ? { have: have as number, total: total as number, bytes: bytes as number } : null;
  } catch {
    return null;
  }
}
