import { gzipSync } from 'node:zlib';
import type { Plugin } from 'vite';

/**
 * 0.42.0 (D19, F1): the production build fails when MapLibre would load with the first page or with the map page itself, when any chunk
 * imports a chunk holding it statically (it is reached only through a dynamic import: loadMapLibre), when the map chunk grows past
 * 1,500 kB, or when the map worker is not under tech/ (where the phone's service worker, scoped to /tech, can keep it).
 * 0.43.0 (D13): also when help code other than src/help/shell/ loads with the first page, when both help languages share a chunk, or when
 * help grows past its budgets. `gzip` is the chunk's gzip size (the build measures it; tests may leave it out, and then `size` counts).
 */
export type GuardChunk = { fileName: string; isEntry: boolean; imports: string[]; dynamicImports: string[]; modules: string[]; size: number; gzip?: number };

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

/** The help budgets in KB of gzip, 1 KB = 1024 bytes (F23); languageKb is 110 from Help 2, 0.44.0 (E19). */
export const HELP_BUDGETS = { codeKb: 25, languageKb: 110 } as const;
const KiB = 1024;
const LANGUAGE_MODULES = { en: '\0virtual:cmx-help/en', ar: '\0virtual:cmx-help/ar' } as const;
const LANGUAGE_NAMES = { en: 'English', ar: 'Arabic' } as const;
const norm = (id: string) => id.split('\\').join('/');
/** A module of the app's src/help/ (a dependency's own src/help/ folder is not help). */
const isHelpModule = (id: string) => norm(id).includes('/src/help/') && !norm(id).includes('/node_modules/');
const isShellModule = (id: string) => norm(id).includes('/src/help/shell/');
const holdsLanguage = (c: GuardChunk, lang: keyof typeof LANGUAGE_MODULES) => c.modules.includes(LANGUAGE_MODULES[lang]);
const isLanguageChunk = (c: GuardChunk) => holdsLanguage(c, 'en') || holdsLanguage(c, 'ar');
const gz = (c: GuardChunk) => c.gzip ?? c.size;
const sumGz = (list: GuardChunk[]) => list.reduce((s, c) => s + gz(c), 0);
/** Whole KB for a budget message, rounded up, so a module just over its budget never reads as the budget itself. */
const KB = (bytes: number) => Math.ceil(bytes / KiB);
/** A module as a message names it: from src/help/ on, or the virtual module's name. */
const shown = (id: string) => (id.startsWith('\0') ? id.slice(1) : (/src\/help\/.*$/.exec(norm(id))?.[0] ?? norm(id)));
/** The help code: chunks with src/help/ modules that are neither in the first load nor a language module. */
const helpCode = (chunks: GuardChunk[], first: Set<string>) => chunks.filter((c) => c.modules.some(isHelpModule) && !first.has(c.fileName) && !isLanguageChunk(c));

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
  return [...problems, ...checkHelp(chunks, first)];
}

/** D13's help rules (Review Focus 1): only src/help/shell/ and virtual:cmx-help/meta load with the first page; the two languages apart; the budgets. */
function checkHelp(chunks: GuardChunk[], first: Set<string>): string[] {
  const problems: string[] = [];
  for (const c of chunks.filter((x) => first.has(x.fileName)))
    for (const m of c.modules)
      if ((isHelpModule(m) && !isShellModule(m)) || m === LANGUAGE_MODULES.en || m === LANGUAGE_MODULES.ar)
        problems.push(`Help code ${shown(m)} is in the first load (${c.fileName}).`);
  for (const c of chunks)
    if (holdsLanguage(c, 'en') && holdsLanguage(c, 'ar')) problems.push(`The English and Arabic help text are in one chunk (${c.fileName}).`);
  for (const lang of ['en', 'ar'] as const)
    for (const c of chunks.filter((x) => holdsLanguage(x, lang)))
      if (gz(c) > HELP_BUDGETS.languageKb * KiB)
        problems.push(`The ${LANGUAGE_NAMES[lang]} help text is ${KB(gz(c))} KB gzip; the budget is ${HELP_BUDGETS.languageKb} KB.`);
  const code = sumGz(helpCode(chunks, first));
  if (code > HELP_BUDGETS.codeKb * KiB) problems.push(`Help code is ${KB(code)} KB gzip; the budget is ${HELP_BUDGETS.codeKb} KB.`);
  // Until something imports help (Task 2 ships no help code), there is no text chunk to want.
  if (chunks.some((c) => c.modules.some(isHelpModule)) && !chunks.some((c) => holdsLanguage(c, 'en'))) problems.push('The help text chunk is missing.');
  return problems;
}

/** F1's problem with the map worker among the build's file names: missing, or not under tech/. */
export function checkWorker(fileNames: string[]): string[] {
  const workers = fileNames.filter((f) => /maplibre.*worker/.test(baseName(f)));
  if (workers.length === 0) return ['The map worker is missing.'];
  return workers.filter((f) => !f.startsWith('tech/'))
    .map((f) => `The map worker ${f} must be under tech/ so the phone's service worker can keep it.`);
}

/**
 * The build step: fails the build on a problem, and logs the first page's and the map's weight when all is well, then the main chunk's gzip
 * (for the release's "+4 KB" check against Vite's own gzip column) and the help figures. The log uses kB of 1000 bytes, as Vite prints them;
 * the help budget messages use KB of 1024 bytes (F23).
 */
export function bundleGuard(): Plugin {
  let sizes: { first: number; map: number; main: number; helpCode: number; en: number; ar: number } | null = null;
  return {
    name: 'bundle-guard',
    apply: 'build',
    // After Vite's own plugins, so the worker file it emits in generateBundle is in the bundle.
    enforce: 'post',
    generateBundle(_options, bundle) {
      const chunks: GuardChunk[] = [];
      for (const out of Object.values(bundle))
        if (out.type === 'chunk')
          chunks.push({
            fileName: out.fileName, isEntry: out.isEntry, imports: out.imports, dynamicImports: out.dynamicImports, modules: Object.keys(out.modules),
            size: Buffer.byteLength(out.code), gzip: gzipSync(out.code).length,
          });
      const problems = [...checkBundle(chunks), ...checkWorker(Object.values(bundle).map((o) => o.fileName))];
      if (problems.length > 0) this.error(`bundle-guard: ${problems.join(' ')}`);
      const sum = (list: GuardChunk[]) => list.reduce((s, c) => s + c.size, 0);
      const first = firstLoad(chunks);
      sizes = {
        first: sum(first), map: sum(chunks.filter(isMapChunk)), main: sumGz(chunks.filter((c) => c.isEntry)),
        helpCode: sumGz(helpCode(chunks, new Set(first.map((c) => c.fileName)))),
        en: sumGz(chunks.filter((c) => holdsLanguage(c, 'en'))), ar: sumGz(chunks.filter((c) => holdsLanguage(c, 'ar'))),
      };
    },
    closeBundle() {
      if (!sizes) return;
      const kB1 = (bytes: number) => (bytes / 1000).toFixed(1);
      console.log(`bundle-guard: first load ${kB(sizes.first)} kB, map ${kB(sizes.map)} kB, main ${(sizes.main / 1000).toFixed(2)} kB gzip, `
        + `help code ${kB1(sizes.helpCode)} kB gz, en ${kB1(sizes.en)} kB gz, ar ${kB1(sizes.ar)} kB gz`);
    },
  };
}
