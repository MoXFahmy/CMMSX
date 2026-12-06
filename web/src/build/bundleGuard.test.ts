import { afterEach, describe, expect, it, vi } from 'vitest';
import { bundleGuard, checkBundle, checkWorker, MAP_WORKER_FILES, type GuardChunk } from './bundleGuard';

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

  it('logs the first load and the map sizes when all is well', () => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    const r = run(bundleOf(out(entry()), out(mantine), out(mapPage()), out(mapChunk()), worker));
    expect(r.thrown).toBeUndefined();
    (r.plugin.closeBundle as () => void)();
    expect(log).toHaveBeenCalledWith('bundle-guard: first load 700 kB, map 1120 kB');
  });
});
