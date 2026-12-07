import { useEffect, useState } from 'react';
import { markRead, readIds, READ_KEY, type HelpStore } from './shell/seen';

/** The window event dispatched when this tab reads a guide: the storage event reaches only the other tabs, so this tab's ticks re-read on this. */
export const READ_EVENT = 'cmx-help-read';

/** Marks `id` read in `s` and tells this tab (`target`, the window), so every tick re-reads at once. */
export function noteRead(id: string, s: HelpStore, target: Pick<EventTarget, 'dispatchEvent'>): void {
  markRead(id, s);
  target.dispatchEvent(new Event(READ_EVENT));
}

/** Marks the guide on screen read (the guide page, and a guide opened in the drawer); null marks nothing. */
export function useMarkRead(id: string | null): void {
  useEffect(() => {
    if (!id) return;
    try {
      noteRead(id, window.localStorage, window);
    } catch { /* no localStorage */ }
  }, [id]);
}

/** The guides this browser has read (the ticks), read after the first render and again whenever this tab or another one reads one. */
export function useReadIds(): string[] {
  const [ids, setIds] = useState<string[]>([]);
  useEffect(() => {
    const read = () => {
      try {
        setIds(readIds(window.localStorage));
      } catch {
        setIds([]);
      }
    };
    read();
    const onStorage = (e: StorageEvent) => { if (e.key === null || e.key === READ_KEY) read(); };
    window.addEventListener('storage', onStorage);
    window.addEventListener(READ_EVENT, read);
    return () => {
      window.removeEventListener('storage', onStorage);
      window.removeEventListener(READ_EVENT, read);
    };
  }, []);
  return ids;
}
