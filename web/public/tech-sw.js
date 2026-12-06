// Service worker for the technician view. Its scope is /tech, so office pages are never served from the phone's copy.
// It keeps every file of the current release on the device, so /tech opens with no connection (the Android app starts
// there). /api is never cached. A new release is picked up the next time the app opens with a connection.
const PREFIX = 'cmms-tech-';
const META = 'cmms-tech-meta';
const NAVIGATION_TIMEOUT_MS = 4000;
// 0.42.0 (D20): the map's code, styles and worker and the other glyphs are left out of the release copy (only map users need them):
// they are kept here the first time they load, and a release never wipes this cache (its name doesn't start with PREFIX). The fallback
// background's one glyph file also comes with the release (final review M-m), so offline its cluster counts draw on any phone.
// Bump the name if the glyph file ever changes (it has no hash, so a kept copy is never replaced). `activate` deletes only `cmms-tech-*`
// caches, so an old `cmx-map-*` cache is left behind when the name is bumped: delete old `cmx-map-*` names in `activate` at the same time.
const MAP_CACHE = 'cmx-map-v1';

self.addEventListener('install', (event) => {
  event.waitUntil((async () => {
    const res = await fetch('/tech-precache.json', { cache: 'no-store' });
    const { version, files } = await res.json();
    const cache = await caches.open(PREFIX + version);
    await cache.addAll(files.map((f) => '/' + f));
    await (await caches.open(META)).put('/current', new Response(version));
    await self.skipWaiting();
  })());
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    const current = await (await (await caches.open(META)).match('/current'))?.text();
    for (const name of await caches.keys())
      if (name.startsWith(PREFIX) && name !== PREFIX + current) await caches.delete(name);
    await self.clients.claim();
  })());
});

/** A file of the map: MapLibre's chunk and styles (/assets/), its worker (/tech/, F1), or a fallback glyph range (/map-glyphs/). */
const isMapFile = (path) => /^\/(assets|tech)\/[^/]*maplibre[^/]*$/.test(path) || path.startsWith('/map-glyphs/');

/** A hashed file's name without its last "-hash": /assets/maplibre-B1x9.js and /assets/maplibre-Q7k2.js are the same file. */
const baseName = (path) => {
  const slash = path.lastIndexOf('/');
  const file = path.slice(slash + 1);
  const dot = file.lastIndexOf('.');
  const stem = dot > 0 ? file.slice(0, dot) : file;
  const dash = stem.lastIndexOf('-');
  return path.slice(0, slash + 1) + (dash > 0 ? stem.slice(0, dash) : stem) + (dot > 0 ? file.slice(dot) : '');
};

/**
 * The map cache: the kept copy first (also offline); for glyphs, also the release's copy (the fallback glyph file is precached). Otherwise
 * the network, keeping a good answer; a newer release's copy of a hashed file replaces the older one. The glyphs have no hash, so nothing is
 * replaced for them.
 */
const mapFile = async (req, path) => {
  const cache = await caches.open(MAP_CACHE);
  const hit = (await cache.match(req)) ?? (path.startsWith('/map-glyphs/') ? await caches.match(req) : undefined);
  if (hit) return hit;
  const res = await fetch(req);
  if (!res.ok) return res;
  await cache.put(req, res.clone());
  if (!path.startsWith('/map-glyphs/')) {
    const base = baseName(path);
    for (const old of await cache.keys()) {
      const oldPath = new URL(old.url).pathname;
      if (oldPath !== path && baseName(oldPath) === base) await cache.delete(old);
    }
  }
  return res;
};

/** The saved copy of the app's page (the single-page app answers every /tech address with it). */
const savedPage = async () => (await caches.match('/index.html')) ?? Response.error();

self.addEventListener('fetch', (event) => {
  const req = event.request;
  const url = new URL(req.url);
  if (req.method !== 'GET' || url.origin !== self.location.origin || url.pathname.startsWith('/api/')) return;
  if (isMapFile(url.pathname)) { event.respondWith(mapFile(req, url.pathname)); return; }
  if (req.mode === 'navigate') {
    // Pages: the network when it answers in time, otherwise the saved app (no signal, or too slow to wait for).
    event.respondWith(new Promise((resolve) => {
      let done = false;
      const fallback = () => { if (!done) { done = true; resolve(savedPage()); } };
      const timer = setTimeout(fallback, NAVIGATION_TIMEOUT_MS);
      fetch(req).then((res) => { if (!done) { done = true; clearTimeout(timer); resolve(res); } }, () => { clearTimeout(timer); fallback(); });
    }));
    return;
  }
  // Files of the release (hashed names, never change): the saved copy first.
  event.respondWith(caches.match(req).then((hit) => hit ?? fetch(req)));
});
