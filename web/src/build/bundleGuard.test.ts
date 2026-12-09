import { gzipSync } from 'node:zlib';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { bundleGuard, checkBundle, checkWorker, HELP_BUDGETS, MAP_WORKER_FILES, type GuardChunk } from './bundleGuard';

/** 0.42.0 (D19): MapLibre never loads with the first page or the map page; the map chunk stays under 1,500 kB; its worker sits under /tech/ (F1). */
const LIB = '/build/web/node_modules/maplibre-gl/dist/maplibre-gl.mjs';
const chunk = (fileName: string, over: Partial<GuardChunk> = {}): GuardChunk =>
  ({ fileName, isEntry: false, imports: [], dynamicImports: [], modules: [`/build/web/src/${fileName}.ts`], size: 1_000, ...over });

const entry = (over: Partial<GuardChunk> = {}) => chunk('assets/index-A1.js', { isEntry: true, imports: ['assets/mantine-M1.js'], dynamicImports: ['assets/MapPage-D3.js'], size: 400_000, ...over });
const mantine = chunk('assets/mantine-M1.js', { size: 300_000 });
const mapPage = (over: Partial<GuardChunk> = {}) => chunk('assets/MapPage-D3.js', { imports: ['assets/mantine-M1.js'], dynamicImports: ['assets/maplibre-B1.js'], modules: ['/build/web/src/pages/map/MapPage.tsx', '/build/web/src/map/MapView.tsx'], ...over });
const mapChunk = (over: Partial<GuardChunk> = {}) => chunk('assets/maplibre-B1.js', { modules: [LIB, '/build/web/src/map/maplibre.ts'], size: 1_120_000, ...over });

describe('bundle guard', () => {
  it('passes MapLibre only in the dynamically imported maplibre chunk', () => {
    expect(checkBundle([entry(), mantine, mapPage(), mapChunk()])).toEqual([]);
  });

  it('names a chunk the entry imports statically that holds maplibre-gl', () => {
    const shared = chunk('assets/vendor-V1.js', { modules: [LIB] });
    const problems = checkBundle([entry({ imports: ['assets/mantine-M1.js'] }), { ...mantine, imports: ['assets/vendor-V1.js'] }, shared, mapPage(), mapChunk()]);
    expect(problems).toHaveLength(1);
    expect(problems[0]).toContain('assets/vendor-V1.js');
  });

  it('refuses maplibre-gl in the entry itself', () => {
    expect(checkBundle([entry({ modules: ['/build/web/src/main.tsx', LIB] }), mantine, mapPage(), mapChunk()])[0]).toContain('assets/index-A1.js');
  });

  it('refuses maplibre-gl in the MapPage chunk', () => {
    const problems = checkBundle([entry(), mantine, mapPage({ modules: ['/build/web/src/pages/map/MapPage.tsx', LIB] }), mapChunk()]);
    expect(problems).toHaveLength(1);
    expect(problems[0]).toContain('assets/MapPage-D3.js');
  });

  it('refuses a static import of the maplibre chunk from any chunk: it is reached only through a dynamic import (review of Task 12)', () => {
    const problems = checkBundle([entry(), mantine, mapPage({ imports: ['assets/mantine-M1.js', 'assets/maplibre-B1.js'], dynamicImports: [] }), mapChunk()]);
    expect(problems).toHaveLength(1);
    expect(problems[0]).toContain('assets/maplibre-B1.js');
    expect(problems[0]).toContain('assets/MapPage-D3.js');
    const lazy = chunk('assets/LocationsPage-L1.js', { imports: ['assets/maplibre-B1.js'] });
    expect(checkBundle([entry({ dynamicImports: ['assets/MapPage-D3.js', 'assets/LocationsPage-L1.js'] }), mantine, mapPage(), lazy, mapChunk()])[0]).toContain('assets/LocationsPage-L1.js');
  });

  it('refuses a map chunk over 1,500 kB', () => {
    expect(checkBundle([entry(), mantine, mapPage(), mapChunk({ size: 1_500_000 })])).toEqual([]);
    const problems = checkBundle([entry(), mantine, mapPage(), mapChunk({ size: 1_600_000 })]);
    expect(problems).toHaveLength(1);
    expect(problems[0]).toContain('assets/maplibre-B1.js');
    expect(problems[0]).toContain('1,500 kB');
  });

  it('says when there is no map chunk', () => {
    expect(checkBundle([entry(), mantine, mapPage()])).toEqual(['The map chunk is missing.']);
    expect(checkBundle([entry(), mantine, mapPage(), mapChunk({ modules: ['/build/web/src/map/maplibre.ts'] })])).toContain('The map chunk is missing.');
  });

  it('wants the map worker under tech/, inside the phone service worker\'s scope', () => {
    expect(MAP_WORKER_FILES.startsWith('tech/')).toBe(true);
    expect(checkWorker(['assets/index-A1.js', 'tech/maplibre-gl-worker-W1.js'])).toEqual([]);
    expect(checkWorker(['assets/maplibre-gl-worker-W1.js'])[0]).toContain('assets/maplibre-gl-worker-W1.js');
    expect(checkWorker(['assets/index-A1.js'])).toEqual(['The map worker is missing.']);
  });
});

/**
 * 0.43.0 (D13, Review Focus 1): help never loads with the first page but for src/help/shell/ and virtual:cmx-help/meta; the two languages are in
 * separate chunks; each language module is at most 40 KB gzip and the rest of the help code at most 25 KB gzip (1 KB = 1024 bytes, F23).
 */
describe('bundle guard: help', () => {
  const HELP = '/build/web/src/help';
  const EN = '\0virtual:cmx-help/en';
  const AR = '\0virtual:cmx-help/ar';
  const META = '\0virtual:cmx-help/meta';
  const KB = 1024;
  const helpEntry = (over: Partial<GuardChunk> = {}) => entry({
    dynamicImports: ['assets/MapPage-D3.js', 'assets/HelpPages-H1.js'],
    modules: ['/build/web/src/main.tsx', `${HELP}/shell/HelpButton.tsx`, `${HELP}/shell/version.ts`, META],
    gzip: 300 * KB, ...over,
  });
  const helpPages = (over: Partial<GuardChunk> = {}) => chunk('assets/HelpPages-H1.js', {
    imports: ['assets/mantine-M1.js'], dynamicImports: ['assets/en-E1.js', 'assets/ar-A1.js'],
    modules: [`${HELP}/HelpPages.tsx`, `${HELP}/content.ts`, `${HELP}/search.ts`], gzip: 12 * KB, ...over,
  });
  const enChunk = (over: Partial<GuardChunk> = {}) => chunk('assets/en-E1.js', { modules: [EN, `${HELP}/shots/en/phone/tech-start-job/list.webp`], gzip: 30 * KB, ...over });
  const arChunk = (over: Partial<GuardChunk> = {}) => chunk('assets/ar-A1.js', { modules: [AR, `${HELP}/shots/ar/phone/tech-start-job/list.webp`], gzip: 33 * KB, ...over });
  const help = () => [mantine, mapPage(), mapChunk(), helpPages(), enChunk(), arChunk()];

  it('keeps the budgets Help 2 raises', () => {
    expect(HELP_BUDGETS).toEqual({ codeKb: 25, languageKb: 110 });
  });

  it('passes help in lazy chunks, with only the shell and virtual:cmx-help/meta in the entry', () => {
    expect(checkBundle([helpEntry(), ...help()])).toEqual([]);
  });

  it('refuses a help module in the entry', () => {
    const problems = checkBundle([helpEntry({ modules: ['/build/web/src/main.tsx', `${HELP}/search.ts`, `${HELP}/shell/HelpButton.tsx`] }), ...help()]);
    expect(problems).toEqual(['Help code src/help/search.ts is in the first load (assets/index-A1.js).']);
  });

  it('refuses a help module in a chunk the entry imports statically, however deep', () => {
    const shared = chunk('assets/shared-S1.js', { modules: [`${HELP}/GuideView.tsx`] });
    const problems = checkBundle([helpEntry(), { ...mantine, imports: ['assets/shared-S1.js'] }, shared, mapPage(), mapChunk(), helpPages(), enChunk(), arChunk()]);
    expect(problems).toEqual(['Help code src/help/GuideView.tsx is in the first load (assets/shared-S1.js).']);
  });

  it('refuses a language module in the first load', () => {
    const problems = checkBundle([helpEntry({ modules: ['/build/web/src/main.tsx', EN] }), mantine, mapPage(), mapChunk(), helpPages(), arChunk()]);
    expect(problems).toContain('Help code virtual:cmx-help/en is in the first load (assets/index-A1.js).');
  });

  it('refuses the English and Arabic help text in one chunk', () => {
    const both = chunk('assets/en-E1.js', { modules: [EN, AR], gzip: 30 * KB });
    const problems = checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), both]);
    expect(problems).toEqual(['The English and Arabic help text are in one chunk (assets/en-E1.js).']);
  });

  it('refuses a language module over 110 KB gzip', () => {
    expect(checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), enChunk({ gzip: 100 * KB }), arChunk({ gzip: 100 * KB })])).toEqual([]);
    expect(checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), enChunk({ gzip: 110 * KB }), arChunk()])).toEqual([]);
    expect(checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), enChunk({ gzip: 111 * KB }), arChunk()]))
      .toEqual(['The English help text is 111 KB gzip; the budget is 110 KB.']);
    expect(checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), enChunk(), arChunk({ gzip: 111 * KB })]))
      .toEqual(['The Arabic help text is 111 KB gzip; the budget is 110 KB.']);
  });

  it('refuses help code over 25 KB gzip, summed over the lazy chunks but for the first load and the two languages', () => {
    const drawer = chunk('assets/HelpDrawer-R1.js', { modules: [`${HELP}/HelpDrawer.tsx`], gzip: 6 * KB });
    expect(checkBundle([helpEntry(), ...help(), drawer])).toEqual([]); // 12 + 6
    const problems = checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages({ gzip: 20 * KB }), drawer, enChunk(), arChunk()]);
    expect(problems).toEqual(['Help code is 26 KB gzip; the budget is 25 KB.']);
  });

  it('measures the raw size when a chunk has no gzip figure', () => {
    expect(checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), enChunk({ gzip: undefined, size: 111 * KB }), arChunk()]))
      .toEqual(['The English help text is 111 KB gzip; the budget is 110 KB.']);
  });

  it('says when the English help text chunk is missing, but only once the bundle holds help code', () => {
    expect(checkBundle([helpEntry(), mantine, mapPage(), mapChunk(), helpPages(), arChunk()])).toEqual(['The help text chunk is missing.']);
    expect(checkBundle([entry(), mantine, mapPage(), mapChunk()])).toEqual([]);
  });
});

describe('bundle guard plugin', () => {
  afterEach(() => vi.restoreAllMocks());
  type Out = { type: 'chunk'; fileName: string; isEntry: boolean; imports: string[]; dynamicImports: string[]; modules: Record<string, unknown>; code: string } | { type: 'asset'; fileName: string };
  const out = (c: GuardChunk): Out => ({ type: 'chunk', fileName: c.fileName, isEntry: c.isEntry, imports: c.imports, dynamicImports: c.dynamicImports, modules: Object.fromEntries(c.modules.map((m) => [m, {}])), code: 'x'.repeat(c.size) });
  const bundleOf = (...items: Out[]) => Object.fromEntries(items.map((o) => [o.fileName, o]));
  const run = (bundle: Record<string, Out>) => {
    const plugin = bundleGuard();
    const errors: string[] = [];
    const ctx = { error: (m: string) => { errors.push(m); throw new Error(m); } };
    let thrown: unknown;
    try { (plugin.generateBundle as (this: unknown, o: unknown, b: unknown) => void).call(ctx, {}, bundle); } catch (e) { thrown = e; }
    return { plugin, errors, thrown };
  };
  const worker: Out = { type: 'asset', fileName: 'tech/maplibre-gl-worker-W1.js' };

  it('runs only in the build', () => {
    expect(bundleGuard().apply).toBe('build');
  });

  it('fails the build on a problem', () => {
    const r = run(bundleOf(out(entry({ modules: [LIB] })), out(mantine), out(mapPage()), out(mapChunk()), worker));
    expect(r.errors).toHaveLength(1);
    expect(r.errors[0]).toContain('assets/index-A1.js');
  });

  it('fails the build when the worker is not under tech/', () => {
    const r = run(bundleOf(out(entry()), out(mantine), out(mapPage()), out(mapChunk()), { type: 'asset', fileName: 'assets/maplibre-gl-worker-W1.js' }));
    expect(r.errors[0]).toContain('assets/maplibre-gl-worker-W1.js');
  });

  const gz = (bytes: number) => gzipSync('x'.repeat(bytes)).length;

  it('logs the first load, the map, the main chunk\'s gzip and the help figures when all is well', () => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    const r = run(bundleOf(out(entry()), out(mantine), out(mapPage()), out(mapChunk()), worker));
    expect(r.thrown).toBeUndefined();
    (r.plugin.closeBundle as () => void)();
    expect(log).toHaveBeenCalledWith(`bundle-guard: first load 700 kB, map 1120 kB, main ${(gz(400_000) / 1000).toFixed(2)} kB gzip, help code 0.0 kB gz, en 0.0 kB gz, ar 0.0 kB gz`);
  });

  it('measures each chunk\'s gzip: a language module of 100 kB that packs small passes', () => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    const pages = chunk('assets/HelpPages-H1.js', { modules: ['/build/web/src/help/HelpPages.tsx'], size: 50_000 });
    const en = chunk('assets/en-E1.js', { modules: ['\0virtual:cmx-help/en'], size: 100_000 });
    const ar = chunk('assets/ar-A1.js', { modules: ['\0virtual:cmx-help/ar'], size: 120_000 });
    const r = run(bundleOf(out(entry()), out(mantine), out(mapPage()), out(mapChunk()), out(pages), out(en), out(ar), worker));
    expect(r.thrown).toBeUndefined();
    (r.plugin.closeBundle as () => void)();
    const kb1 = (bytes: number) => (bytes / 1000).toFixed(1);
    expect(log).toHaveBeenCalledWith(`bundle-guard: first load 700 kB, map 1120 kB, main ${(gz(400_000) / 1000).toFixed(2)} kB gzip, help code ${kb1(gz(50_000))} kB gz, en ${kb1(gz(100_000))} kB gz, ar ${kb1(gz(120_000))} kB gz`);
  });

  it('fails the build on a help problem', () => {
    const search = chunk('assets/index-A1.js', { isEntry: true, imports: ['assets/mantine-M1.js'], modules: ['/build/web/src/main.tsx', '/build/web/src/help/search.ts'], size: 400_000 });
    const en = chunk('assets/en-E1.js', { modules: ['\0virtual:cmx-help/en'] });
    const r = run(bundleOf(out(search), out(mantine), out(mapPage()), out(mapChunk()), out(en), worker));
    expect(r.errors).toEqual(['bundle-guard: Help code src/help/search.ts is in the first load (assets/index-A1.js).']);
  });
});
