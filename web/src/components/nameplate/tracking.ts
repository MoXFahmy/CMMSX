import type { NameplateReadingView } from '@/api/types';
import { isWorking } from './review';

/**
 * Nameplate readings the person left while they were still being read (0.32.0): watched while the app is open, so a notice can say when one
 * is ready. Kept in memory only; a reload forgets them (the asset's banner still shows a waiting reading). Pure: no React here.
 */
export type TrackedReading = { id: string; assetId: string; label: string };

let tracked: TrackedReading[] = [];
const listeners = new Set<() => void>();
const changed = () => listeners.forEach((l) => l());

/** For `useSyncExternalStore`: called after each change. Returns the unsubscribe. */
export function subscribeTracked(listener: () => void): () => void {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

/** The readings being watched (the same array until something changes). */
export const trackedReadings = (): TrackedReading[] => tracked;

/** Watch a reading. False when it is already watched (nothing changes). */
export function trackReading(r: TrackedReading): boolean {
  if (tracked.some((x) => x.id === r.id)) return false;
  tracked = [...tracked, r];
  changed();
  return true;
}

/** Stop watching: its dialog is showing it again, or it is done. */
export function untrackReading(id: string): void {
  if (!tracked.some((x) => x.id === id)) return;
  tracked = tracked.filter((x) => x.id !== id);
  changed();
}

/**
 * Whether a reading should be watched once its dialog goes away (closed, a route change, or an upload that finished after it closed):
 * yes while it may still be queued or being read, including before its first answer and through a dropped connection; no once it is
 * finished (the asset's banner shows it) or gone or out of reach (404, 403).
 */
export function shouldTrack(readingId: string | null | undefined, reading: NameplateReadingView | null | undefined, error?: unknown): boolean {
  if (!readingId) return false;
  const status = (error as { status?: number } | null | undefined)?.status;
  if (status === 404 || status === 403) return false;
  return !reading || isWorking(reading.status);
}
