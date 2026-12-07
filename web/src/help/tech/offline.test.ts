import { describe, expect, it } from 'vitest';
import { offlineKey, offlineState, saveDataOn } from '../shell/offlineState';
import type { Guide, HelpContent } from '../types';
import { HELP_BUDGET, HELP_CACHE, offlineList, syncHelpPictures, type SyncDeps } from './offline';

const ORIGIN = 'https://cmx.test';
const keyOf = (req: RequestInfo | URL) => new URL(typeof req === 'string' || req instanceof URL ? req : req.url, ORIGIN).href;

/** An in-memory Cache, keyed by full URL as the browser's is. */
class FakeCache {
  entries = new Map<string, Response>();
  async match(req: RequestInfo | URL) { return this.entries.get(keyOf(req))?.clone(); }
  async put(req: RequestInfo | URL, res: Response) { this.entries.set(keyOf(req), res); }
  async delete(req: RequestInfo | URL) { return this.entries.delete(keyOf(req)); }
  async keys() { return [...this.entries.keys()].map((u) => new Request(u)); }
  paths() { return [...this.entries.keys()].map((u) => new URL(u).pathname).sort(); }
}
const fakeCaches = () => {
  const stores = new Map<string, FakeCache>();
  const store = (name: string) => { if (!stores.has(name)) stores.set(name, new FakeCache()); return stores.get(name)!; };
  return { stores, store, caches: { open: async (name: string) => store(name) as unknown as Cache } };
};
/** A Map-backed fake of localStorage's two calls. */
const storage = () => {
  const m = new Map<string, string>();
  return { getItem: (k: string) => m.get(k) ?? null, setItem: (k: string, v: string) => { m.set(k, v); }, m };
};
/** A fetch that answers `size` bytes per picture after a tick, counting the calls and the most running at once. */
const fakeFetch = (size = 1000, fail: string[] = []) => {
  const calls: string[] = [];
  let running = 0;
  let most = 0;
  const fn = (async (input: RequestInfo | URL) => {
    const url = new URL(keyOf(input)).pathname;
    calls.push(url);
    running += 1;
    most = Math.max(most, running);
    await new Promise((r) => setTimeout(r, 1));
    running -= 1;
    if (fail.includes(url)) throw new TypeError('Failed to fetch');
    return new Response(new Uint8Array(size), { headers: { 'content-type': 'image/webp' } });
  }) as typeof fetch;
  return { fn, calls, most: () => most };
};

const shot = (url: string | null) => ({ url, w: 720, h: 1560, scale: 2, boxes: {} });
const guide = (id: string, over: Partial<Guide> = {}): Guide => ({
  id, kind: 'task', device: 'phone', module: 'jobs', roles: ['technician'], since: '0.43.0', routes: ['/tech'], permissions: [],
  title: id, summary: id, keywords: [], other: { title: id, keywords: [] }, steps: [], related: [], ...over,
});
const content = (guides: Guide[]): HelpContent => ({
  lang: 'en', guides, modules: [], paths: { technician: [], engineer: [], storekeeper: [], admin: [] }, synonyms: [], whatsNew: [],
});
/** Phone guides kept offline with `n` pictures in all, one per step. */
const pictures = (n: number) => content([guide('tech-many', {
  offline: true, steps: Array.from({ length: n }, (_, i) => ({ text: `Step ${i + 1}`, shot: shot(`/assets/help/p${i}-x1.webp`) })),
})]);

const deps = (over: Partial<SyncDeps> & Pick<SyncDeps, 'content'>, c = fakeCaches(), s = storage(), f = fakeFetch()): SyncDeps & { c: typeof c; s: typeof s; f: typeof f } => ({
  lang: 'en', caches: c.caches, fetch: f.fn, saveData: false, storage: s, c, s, f, ...over,
});

describe('the help pictures kept on the phone (test 21)', () => {
  it('lists each picture of the offline phone guides once, never a desktop guide\'s or a missing one', () => {
    const list = offlineList(content([
      guide('tech-job-start', { offline: true, steps: [{ text: 'a', shot: shot('/assets/help/a-1.webp') }, { text: 'b', shot: shot('/assets/help/b-1.webp') }] }),
      guide('tech-job-hold', { offline: true, steps: [{ text: 'a', shot: shot('/assets/help/a-1.webp') }, { text: 'c', shot: shot(null) }, { text: 'd', shot: null }] }),
      guide('tech-job-map', { steps: [{ text: 'e', shot: shot('/assets/help/e-1.webp') }] }),
      guide('wo-create', { device: 'desktop', offline: true, steps: [{ text: 'f', shot: shot('/assets/help/f-1.webp') }] }),
    ]));
    expect(list).toEqual([{ url: '/assets/help/a-1.webp' }, { url: '/assets/help/b-1.webp' }]);
  });

  it('fetches nothing with Data Saver on', async () => {
    const d = deps({ content: pictures(4), saveData: true });
    expect(await syncHelpPictures(d)).toEqual({ have: 0, total: 4, bytes: 0, skipped: 'saveData' });
    expect(d.f.calls).toEqual([]);
  });

  it('fetches only the missing pictures, never more than three at a time', async () => {
    const d = deps({ content: pictures(10) });
    await d.c.store(HELP_CACHE('en')).put('/assets/help/p0-x1.webp', new Response(new Uint8Array(500)));
    await d.c.store(HELP_CACHE('en')).put('/assets/help/p1-x1.webp', new Response(new Uint8Array(500)));
    expect(await syncHelpPictures(d)).toEqual({ have: 10, total: 10, bytes: 2 * 500 + 8 * 1000 });
    expect(d.f.calls).toHaveLength(8);
    expect(d.f.calls).not.toContain('/assets/help/p0-x1.webp');
    expect(d.f.most()).toBe(3);
    expect(d.c.store(HELP_CACHE('en')).paths()).toHaveLength(10);
  });

  it('stops before the language\'s pictures pass 8 MB', async () => {
    const big = 3 * 1024 * 1024;
    const d = deps({ content: pictures(5) }, undefined, undefined, fakeFetch(big));
    const r = await syncHelpPictures(d);
    expect(r).toEqual({ have: 2, total: 5, bytes: 2 * big, skipped: 'budget' });
    expect(r.bytes).toBeLessThanOrEqual(HELP_BUDGET);
    expect(d.c.store(HELP_CACHE('en')).paths()).toHaveLength(2);
  });

  it('deletes a kept picture that is no longer listed', async () => {
    const d = deps({ content: pictures(1) });
    await d.c.store(HELP_CACHE('en')).put('/assets/help/old-x9.webp', new Response('old'));
    await syncHelpPictures(d);
    expect(d.c.store(HELP_CACHE('en')).paths()).toEqual(['/assets/help/p0-x1.webp']);
  });

  it('leaves out a picture whose fetch fails, without throwing', async () => {
    const d = deps({ content: pictures(3) }, undefined, undefined, fakeFetch(1000, ['/assets/help/p1-x1.webp']));
    expect(await syncHelpPictures(d)).toEqual({ have: 2, total: 3, bytes: 2000 });
  });

  it('never throws without Cache Storage, and still writes the count', async () => {
    const s = storage();
    const d = deps({ content: pictures(2), caches: { open: () => Promise.reject(new TypeError('no caches')) } }, undefined, s);
    expect(await syncHelpPictures(d)).toEqual({ have: 0, total: 2, bytes: 0 });
    expect(offlineState('en', s)).toEqual({ have: 0, total: 2, bytes: 0 });
  });

  it('writes cmx.help.offline.en as { have, total, bytes }, which offlineState reads back', async () => {
    const d = deps({ content: pictures(2) });
    await syncHelpPictures(d);
    expect(JSON.parse(d.s.m.get('cmx.help.offline.en')!)).toEqual({ have: 2, total: 2, bytes: 2000 });
    expect(offlineKey('ar')).toBe('cmx.help.offline.ar');
    expect(offlineState('en', d.s)).toEqual({ have: 2, total: 2, bytes: 2000 });
    expect(offlineState('ar', d.s)).toBeNull();
  });

  it('reads no count from a broken value or a storage that throws', () => {
    const s = storage();
    for (const v of ['{', '[]', '"x"', '{"have":1,"total":2}', '{"have":-1,"total":2,"bytes":0}', '{"have":"1","total":2,"bytes":0}']) {
      s.setItem('cmx.help.offline.en', v);
      expect(offlineState('en', s), v).toBeNull();
    }
    expect(offlineState('en', { getItem: () => { throw new Error('denied'); } })).toBeNull();
  });

  it('reads Data Saver from navigator.connection only when it says so', () => {
    expect(saveDataOn({ connection: { saveData: true } })).toBe(true);
    expect(saveDataOn({ connection: { saveData: false } })).toBe(false);
    expect(saveDataOn({})).toBe(false);
    expect(saveDataOn(undefined)).toBe(false);
  });
});
