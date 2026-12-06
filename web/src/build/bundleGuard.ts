import type { Plugin } from 'vite';

/**
 * 0.42.0 (D19, F1): the production build fails when MapLibre would load with the first page or with the map page itself, when any chunk
 * imports a chunk holding it statically (it is reached only through a dynamic import: loadMapLibre), when the map chunk grows past
 * 1,500 kB, or when the map worker is not under tech/ (where the phone's service worker, scoped to /tech, can keep it).
 */
export type GuardChunk = { fileName: string; isEntry: boolean; imports: string[]; dynamicImports: string[]; modules: string[]; size: number };

/** The most the map chunk may weigh, in bytes (the build's chunkSizeWarningLimit, 1,500 kB). */
export const MAP_CHUNK_LIMIT = 1_500_000;
/** Where the build writes worker files (vite.config.ts `worker`): under tech/, inside the phone service worker's scope. */
export const MAP_WORKER_FILES = 'tech/[name]-[hash].js';

const baseName = (f: string) => f.slice(f.lastIndexOf('/') + 1);
const isLibrary = (id: string) => id.split('\\').join('/').includes('/node_modules/maplibre-gl/');
const holdsLibrary = (c: GuardChunk) => c.modules.some(isLibrary);
const isMapChunk = (c: GuardChunk) => baseName(c.fileName).includes('maplibre') && holdsLibrary(c);
const isMapPage = (c: GuardChunk) => baseName(c.fileName).startsWith('MapPage') || c.modules.some((m) => /\/pages\/map\/MapPage\.tsx?$/.test(m.split('\\').join('/')));
const kB = (bytes: number) => Math.round(bytes / 1000);

/** The chunks a first page loads: the entries and everything they import statically, however deep. */
function firstLoad(chunks: GuardChunk[]): GuardChunk[] {
  const byName = new Map(chunks.map((c) => [c.fileName, c]));
  const seen = new Set<string>();
  const queue = chunks.filter((c) => c.isEntry).map((c) => c.fileName);
  while (queue.length > 0) {
    const name = queue.shift()!;
    if (seen.has(name)) continue;
    seen.add(name);
    queue.push(...(byName.get(name)?.imports ?? []));
  }
  return chunks.filter((c) => seen.has(c.fileName));
}

/** D19's problems with the build's chunks, as sentences naming the file; empty when all is well. */
export function checkBundle(chunks: GuardChunk[]): string[] {
  const problems: string[] = [];
  const first = new Set(firstLoad(chunks).map((c) => c.fileName));
  for (const c of chunks.filter(holdsLibrary)) {
    if (first.has(c.fileName)) problems.push(`${c.fileName} loads with the first page but holds maplibre-gl.`);
    else if (isMapPage(c)) problems.push(`${c.fileName} (the map page) holds maplibre-gl; load it through loadMapLibre.`);
  }
  // A static edge to a chunk holding maplibre-gl loads it with the importer (review of Task 12); one the first page loads is named above.
  const byName = new Map(chunks.map((c) => [c.fileName, c]));
  for (const c of chunks)
    for (const name of c.imports) {
      const target = byName.get(name);
      if (target && holdsLibrary(target) && !first.has(name))
        problems.push(`${c.fileName} imports ${name} statically, which holds maplibre-gl; reach it only through a dynamic import (loadMapLibre).`);
    }
  const maps = chunks.filter(isMapChunk);
  if (maps.length === 0) problems.push('The map chunk is missing.');
  for (const c of maps)
    if (c.size > MAP_CHUNK_LIMIT) problems.push(`${c.fileName} is ${kB(c.size).toLocaleString('en-US')} kB, over the 1,500 kB limit.`);
  return problems;
}

/** F1's problem with the map worker among the build's file names: missing, or not under tech/. */
export function checkWorker(fileNames: string[]): string[] {
  const workers = fileNames.filter((f) => /maplibre.*worker/.test(baseName(f)));
  if (workers.length === 0) return ['The map worker is missing.'];
  return workers.filter((f) => !f.startsWith('tech/'))
    .map((f) => `The map worker ${f} must be under tech/ so the phone's service worker can keep it.`);
}

/** The build step: fails the build on a problem, and logs the first page's and the map's weight when all is well. */
export function bundleGuard(): Plugin {
  let sizes: { first: number; map: number } | null = null;
  return {
    name: 'bundle-guard',
    apply: 'build',
    // After Vite's own plugins, so the worker file it emits in generateBundle is in the bundle.
    enforce: 'post',
    generateBundle(_options, bundle) {
      const chunks: GuardChunk[] = [];
      for (const out of Object.values(bundle))
        if (out.type === 'chunk')
          chunks.push({ fileName: out.fileName, isEntry: out.isEntry, imports: out.imports, dynamicImports: out.dynamicImports, modules: Object.keys(out.modules), size: Buffer.byteLength(out.code) });
      const problems = [...checkBundle(chunks), ...checkWorker(Object.values(bundle).map((o) => o.fileName))];
      if (problems.length > 0) this.error(`bundle-guard: ${problems.join(' ')}`);
      const sum = (list: GuardChunk[]) => list.reduce((s, c) => s + c.size, 0);
      sizes = { first: sum(firstLoad(chunks)), map: sum(chunks.filter(isMapChunk)) };
    },
    closeBundle() {
      if (sizes) console.log(`bundle-guard: first load ${kB(sizes.first)} kB, map ${kB(sizes.map)} kB`);
    },
  };
}
