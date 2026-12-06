/**
 * 0.42.0: a lazy page's file can be gone when it loads: a release replaced it while the tab was open (the old hashed name is a 404), or the
 * phone's service worker dropped the old release under a running page. One reload fetches the new release. The guard makes it once: not
 * again within 30 s (the file is really missing, so the message shows instead of a reload loop), and never offline, where a reload would
 * only show the browser's own error page.
 */
export const RELOAD_KEY = 'cmx-stale-chunk-reload';
export const RELOAD_WINDOW_MS = 30_000;

/** Whether to reload now, given the time of the last such reload as kept in session storage (null when there was none). */
export function shouldReload(lastAt: string | null, now: number, online: boolean): boolean {
  if (!online) return false;
  const last = Number(lastAt);
  return lastAt === null || !Number.isFinite(last) || Math.abs(now - last) >= RELOAD_WINDOW_MS;
}

/**
 * For Vite's `vite:preloadError` (a lazy file failed to load): reloads once and stops Vite throwing; otherwise lets the error through to
 * the lazy page's boundary, which shows its message. True when it reloaded. Without session storage there is no guard, so no reload.
 */
export function reloadOnceOnStaleChunk(
  event: { preventDefault(): void },
  storage: { getItem(key: string): string | null; setItem(key: string, value: string): void },
  now: number,
  online: boolean,
  reload: () => void,
): boolean {
  try {
    if (!shouldReload(storage.getItem(RELOAD_KEY), now, online)) return false;
    storage.setItem(RELOAD_KEY, String(now));
  } catch {
    return false;
  }
  event.preventDefault();
  reload();
  return true;
}
