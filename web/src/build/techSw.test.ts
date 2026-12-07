import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import { describe, expect, it } from 'vitest';

/**
 * 0.42.0 (D20, F1, F9): the phone's service worker keeps the map's code, its worker and the fallback glyphs in their own cache
 * (cmx-map-v1, which a release never wipes) the first time they load, and answers from it after that, also offline.
 * The real public/tech-sw.js runs in node:vm with fake self, caches and fetch.
 */
const source = readFileSync(fileURLToPath(new URL('../../public/tech-sw.js', import.meta.url)), 'utf8');
const ORIGIN = 'https://cmx.test';
const META = 'cmms-tech-meta';
const MAP = 'cmx-map-v1';

const keyOf = (req: Request | string) => (typeof req === 'string' ? new URL(req, ORIGIN).href : req.url);

class FakeCache {
  entries = new Map<string, Response>();
  async match(req: Request | string) { return this.entries.get(keyOf(req))?.clone(); }
  async put(req: Request | string, res: Response) { this.entries.set(keyOf(req), res); }
  async delete(req: Request | string) { return this.entries.delete(keyOf(req)); }
  async keys() { return [...this.entries.keys()].map((u) => new Request(u)); }
  paths() { return [...this.entries.keys()].map((u) => new URL(u).pathname); }
}

type Listener = (event: Record<string, unknown>) => void;

function serviceWorker() {
  const stores = new Map<string, FakeCache>();
  const store = (name: string) => { if (!stores.has(name)) stores.set(name, new FakeCache()); return stores.get(name)!; };
  const caches = {
    open: async (name: string) => store(name),
    // F9: the meta cache is reachable through open() but not listed, as activate's test needs (it would be deleted otherwise).
    keys: async () => [...stores.keys()].filter((n) => n !== META),
    delete: async (name: string) => stores.delete(name),
    match: async (req: Request | string) => {
      for (const c of stores.values()) { const hit = await c.match(req); if (hit) return hit; }
      return undefined;
    },
  };
  const listeners: Record<string, Listener> = {};
  const fetched: string[] = [];
  let network: (req: Request) => Promise<Response> = async (req) => new Response(`network ${new URL(req.url).pathname}`);
  const self = {
    addEventListener: (type: string, fn: Listener) => { listeners[type] = fn; },
    location: { origin: ORIGIN },
    clients: { claim: async () => {} },
    skipWaiting: async () => {},
  };
  const fetchFn = (req: Request) => { fetched.push(new URL(req.url).pathname); return network(req); };
  vm.runInContext(source, vm.createContext({ self, caches, fetch: fetchFn, Response, Request, URL, setTimeout, clearTimeout, console }));

  /** A fetch through the service worker: its answer, or undefined when it lets the browser handle the request. */
  const get = async (path: string, init?: RequestInit) => {
    let answer: Promise<Response> | undefined;
    listeners.fetch({ request: new Request(ORIGIN + path, init), respondWith: (p: Promise<Response>) => { answer = p; } });
    return answer ? await answer : undefined;
  };
  const activate = async () => {
    let done: Promise<unknown> = Promise.resolve();
    listeners.activate({ waitUntil: (p: Promise<unknown>) => { done = p; } });
    await done;
  };
  return { stores, store, get, activate, fetched, offline: () => { network = async () => { throw new TypeError('Failed to fetch'); }; }, answer: (fn: typeof network) => { network = fn; } };
}

describe('phone service worker: the map cache', () => {
  it('keeps the map chunk in cmx-map-v1 and answers from it when the network fails', async () => {
    const sw = serviceWorker();
    expect(await (await sw.get('/assets/maplibre-abc.js'))!.text()).toBe('network /assets/maplibre-abc.js');
    expect(sw.store(MAP).paths()).toEqual(['/assets/maplibre-abc.js']);
    sw.offline();
    expect(await (await sw.get('/assets/maplibre-abc.js'))!.text()).toBe('network /assets/maplibre-abc.js');
    expect(sw.fetched).toEqual(['/assets/maplibre-abc.js']);
  });

  it('drops the older hash of the same file when a new release\'s copy is kept', async () => {
    const sw = serviceWorker();
    await sw.get('/assets/maplibre-abc.js');
    await sw.get('/assets/maplibre-abc.css');
    await sw.get('/assets/maplibre-def.js');
    expect(sw.store(MAP).paths().sort()).toEqual(['/assets/maplibre-abc.css', '/assets/maplibre-def.js']);
  });

  it('keeps the worker under /tech/ the same way (F1)', async () => {
    const sw = serviceWorker();
    await sw.get('/tech/maplibre-gl-worker-k3j9x2.mjs');
    await sw.get('/tech/maplibre-gl-worker-p0q1r2.js');
    expect(sw.store(MAP).paths()).toEqual(['/tech/maplibre-gl-worker-k3j9x2.mjs', '/tech/maplibre-gl-worker-p0q1r2.js']);
    await sw.get('/tech/maplibre-gl-worker-zz9.mjs');
    expect(sw.store(MAP).paths()).toEqual(['/tech/maplibre-gl-worker-p0q1r2.js', '/tech/maplibre-gl-worker-zz9.mjs']);
  });

  it('keeps the fallback glyphs the same way', async () => {
    const sw = serviceWorker();
    await sw.get('/map-glyphs/Noto%20Sans%20Regular/0-255.pbf');
    expect(sw.store(MAP).paths()).toEqual(['/map-glyphs/Noto%20Sans%20Regular/0-255.pbf']);
    sw.offline();
    expect((await sw.get('/map-glyphs/Noto%20Sans%20Regular/0-255.pbf'))!.ok).toBe(true);
  });

  // Final review M-m: the fallback glyph file comes with the release, so a phone that never loaded it still draws cluster counts offline.
  it('answers the fallback glyphs from the release copy offline, never having loaded them', async () => {
    const sw = serviceWorker();
    await sw.store('cmms-tech-v2').put('/map-glyphs/Noto%20Sans%20Regular/0-255.pbf', new Response('glyphs'));
    sw.offline();
    const res = await sw.get('/map-glyphs/Noto%20Sans%20Regular/0-255.pbf');
    expect(await res!.text()).toBe('glyphs');
    expect(sw.fetched).toEqual([]);
  });

  it('keeps nothing that did not load', async () => {
    const sw = serviceWorker();
    sw.answer(async () => new Response('gone', { status: 404 }));
    expect((await sw.get('/assets/maplibre-abc.js'))!.status).toBe(404);
    expect(sw.store(MAP).paths()).toEqual([]);
  });

  it('leaves other files to the release copy and never puts them in the map cache', async () => {
    const sw = serviceWorker();
    await sw.store('cmms-tech-v2').put('/assets/index-A1.js', new Response('saved'));
    expect(await (await sw.get('/assets/index-A1.js'))!.text()).toBe('saved');
    await sw.get('/assets/other-B2.js');
    expect(sw.store(MAP).paths()).toEqual([]);
    expect(await (await sw.get('/tech/notmap-B2.js'))!.text()).toBe('network /tech/notmap-B2.js');
    expect(sw.store(MAP).paths()).toEqual([]);
  });

  it('does not touch /api/ or anything but GET', async () => {
    const sw = serviceWorker();
    expect(await sw.get('/api/tech/bundle')).toBeUndefined();
    expect(await sw.get('/api/maplibre-abc.js')).toBeUndefined();
    expect(await sw.get('/assets/maplibre-abc.js', { method: 'POST', body: 'x' })).toBeUndefined();
    expect(sw.fetched).toEqual([]);
  });

  it('on activate deletes only old release copies: never the map cache or the current release', async () => {
    const sw = serviceWorker();
    await sw.store(META).put('/current', new Response('v2'));
    sw.store('cmms-tech-old');
    sw.store(MAP);
    sw.store('cmms-tech-v2');
    await sw.activate();
    expect([...sw.stores.keys()].sort()).toEqual(['cmms-tech-meta', 'cmms-tech-v2', MAP].sort());
  });
});

/**
 * 0.43.0 (spec §7, Exact values "Phone pictures and the badge"): the help pictures of offline phone guides live in cmms-help-v1-<lang>, which
 * the phone fills after a sync (help/tech/offline.ts). The service worker needs no change for them: activate deletes only old cmms-tech-*
 * copies, and a file of the release is answered from any cache.
 */
describe('phone service worker: the help pictures', () => {
  const HELP = 'cmms-help-v1-en';

  it('keeps the help pictures and the map cache on activate, while old release copies go', async () => {
    const sw = serviceWorker();
    await sw.store(META).put('/current', new Response('v3'));
    await sw.store(HELP).put('/assets/help/job-AbC1.webp', new Response('picture'));
    sw.store('cmms-help-v1-ar');
    sw.store(MAP);
    sw.store('cmms-tech-v1');
    sw.store('cmms-tech-v2');
    sw.store('cmms-tech-v3');
    await sw.activate();
    expect([...sw.stores.keys()].sort()).toEqual([HELP, 'cmms-help-v1-ar', 'cmms-tech-meta', 'cmms-tech-v3', MAP].sort());
    expect(sw.store(HELP).paths()).toEqual(['/assets/help/job-AbC1.webp']);
  });

  it('answers a help picture from cmms-help-v1-en with the network failing', async () => {
    const sw = serviceWorker();
    await sw.store(HELP).put('/assets/help/job-AbC1.webp', new Response('picture'));
    sw.offline();
    const res = await sw.get('/assets/help/job-AbC1.webp');
    expect(await res!.text()).toBe('picture');
    expect(sw.fetched).toEqual([]);
  });
});
