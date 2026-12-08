import { loadHelp } from '../content';
import { OFFLINE_EVENT, offlineKey, saveDataOn, type OfflineState } from '../shell/offlineState';
import type { HelpContent, Lang } from '../types';

/** The Cache Storage of one language's help pictures, apart from `cmms-tech-*`, so the service worker's activate never deletes it. */
const HELP_CACHE_PREFIX = 'cmms-help-v1-';
export const HELP_CACHE = (lang: Lang) => `${HELP_CACHE_PREFIX}${lang}`;
/** The most one language's pictures may take on the phone (Exact values: ≤ 8 MB per language). */
export const HELP_BUDGET = 8 * 1024 * 1024;
/** Pictures fetched at a time. */
const AT_ONCE = 3;

/** The pictures the phone keeps offline: each picture of an `offline: true` phone guide once, in the content's language. */
export function offlineList(content: HelpContent): { url: string; bytes?: number }[] {
  const urls = new Set<string>();
  for (const g of content.guides) {
    if (g.device !== 'phone' || !g.offline) continue;
    for (const s of g.steps) if (s.shot?.url) urls.add(s.shot.url);
  }
  return [...urls].map((url) => ({ url }));
}

export type SyncDeps = {
  lang: Lang;
  content: HelpContent;
  caches: Pick<CacheStorage, 'open' | 'keys' | 'delete'>;
  fetch: typeof fetch;
  saveData: boolean;
  storage: Pick<Storage, 'getItem' | 'setItem'>;
};
export type SyncResult = OfflineState & { skipped?: 'saveData' | 'budget' };

/** A picture's path, which names it in the cache whatever the origin (a relative URL is the page's). */
const pathOf = (url: string) => new URL(url, 'https://cmx.invalid').pathname;

/**
 * Brings one language's help pictures on the phone up to date (spec §7): deletes the pictures no longer listed, fetches the missing ones
 * three at a time (none with Data Saver on), stops before the language's pictures pass 8 MB, and writes `cmx.help.offline.<lang>` =
 * { have, total, bytes } for the Sync page. It never throws: a picture that fails to load is left out, and no Cache Storage at all leaves
 * the count at nothing.
 */
export async function syncHelpPictures(deps: SyncDeps): Promise<SyncResult> {
  const list = offlineList(deps.content);
  let have = 0;
  let bytes = 0;
  let skipped: SyncResult['skipped'];
  try {
    // The other language's pictures stay on the phone after a language switch: drop every help cache but this language's (never cmms-tech-*).
    const mine = HELP_CACHE(deps.lang);
    for (const name of await deps.caches.keys()) if (name.startsWith(HELP_CACHE_PREFIX) && name !== mine) await deps.caches.delete(name);
  } catch { /* the other language's pictures stay; the next sync tries again */ }
  try {
    const cache = await deps.caches.open(HELP_CACHE(deps.lang));
    const wanted = new Set(list.map((p) => pathOf(p.url)));
    const kept = new Set<string>();
    for (const req of await cache.keys()) {
      const path = pathOf(req.url);
      if (!wanted.has(path)) { await cache.delete(req); continue; }
      const res = await cache.match(req);
      if (!res) continue;
      kept.add(path);
      have += 1;
      bytes += (await res.blob()).size;
    }
    const missing = list.filter((p) => !kept.has(pathOf(p.url)));
    if (missing.length > 0 && deps.saveData) skipped = 'saveData';
    else if (missing.length > 0) {
      let next = 0;
      const worker = async () => {
        while (next < missing.length && skipped === undefined) {
          const { url } = missing[next++];
          try {
            const res = await deps.fetch(url);
            if (!res.ok) continue;
            const size = (await res.clone().blob()).size;
            if (skipped !== undefined) return;
            // Counted before the put, so the three at a time never pass the budget together.
            if (bytes + size > HELP_BUDGET) { skipped = 'budget'; return; }
            bytes += size;
            try {
              await cache.put(url, res);
              have += 1;
            } catch {
              bytes -= size; // the phone's storage is full: this one is left out
            }
          } catch { /* no signal, or the file is gone: this one is left out */ }
        }
      };
      await Promise.all(Array.from({ length: Math.min(AT_ONCE, missing.length) }, worker));
    }
  } catch { /* no Cache Storage here (an insecure page, some private modes) */ }
  const state: OfflineState = { have, total: list.length, bytes };
  try {
    deps.storage.setItem(offlineKey(deps.lang), JSON.stringify(state));
  } catch { /* private mode: the Sync page shows no count */ }
  return skipped ? { ...state, skipped } : state;
}

/** The run under way, if any: a second call joins it (same language) or waits for it (the other language). */
let running: { lang: Lang; run: Promise<SyncResult> } | null = null;

/**
 * The phone's call (after a sync, and the Sync page's Download now): the help content in `lang`, then syncHelpPictures with the browser's
 * caches, fetch, Data Saver and localStorage; then the Sync page re-reads the count (OFFLINE_EVENT). One run at a time: a background run
 * and Download now never fetch more than three pictures at once together, and the count is written by the run that saw the cache last.
 * It rejects only when the content itself cannot load; callers ignore that.
 */
export function syncHelpPicturesNow(lang: Lang): Promise<SyncResult> {
  if (running?.lang === lang) return running.run;
  const before = running ? running.run.catch(() => undefined) : Promise.resolve(undefined);
  const run: Promise<SyncResult> = before.then(async () => {
    const content = await loadHelp(lang);
    const result = await syncHelpPictures({
      lang, content, caches: window.caches, fetch: window.fetch.bind(window), saveData: saveDataOn(navigator), storage: window.localStorage,
    });
    window.dispatchEvent(new Event(OFFLINE_EVENT));
    return result;
  }).finally(() => { if (running?.run === run) running = null; });
  running = { lang, run };
  return run;
}
