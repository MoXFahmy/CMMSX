import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

/** 0.42.0 (D19, F1, F8): the source rules that keep MapLibre out of the first page; the bundle guard checks the built result. */
const read = (rel: string) => readFileSync(fileURLToPath(new URL(`../../${rel}`, import.meta.url)), 'utf8');

const sources = Object.entries(
  import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx'], { query: '?raw', import: 'default', eager: true }),
) as [string, string][];

/** Import statements that load maplibre-gl (or a file of it) when the code runs; `import type` is erased and allowed. */
const runtimeImports = (text: string) => [
  ...text.matchAll(/^\s*import\s+(?!type\s)[^;'"]*?from\s*['"](maplibre-gl[^'"]*)['"]/gm),
  ...text.matchAll(/^\s*import\s*['"](maplibre-gl[^'"]*)['"]/gm),
  ...text.matchAll(/^\s*export\s+[^;'"]*?from\s*['"](maplibre-gl[^'"]*)['"]/gm),
  ...text.matchAll(/\bimport\s*\(\s*['"](maplibre-gl[^'"]*)['"]/g),
].map((m) => m[1]);

describe('bundle rules', () => {
  it('loads the map page lazily: the first lazy route in App.tsx, inside a boundary for a file that fails to load', () => {
    const app = read('src/App.tsx');
    expect(app).toContain("lazy(() => import('./pages/map/MapPage'))");
    expect(app).not.toMatch(/^\s*import\s[^;]*from\s*['"]\.\/pages\/map\/MapPage['"]/m);
    expect(app).toMatch(/<Route path="map" element=\{<LazyBoundary message="map\.loadFailed"><Suspense fallback=\{<Loader \/>\}><MapPage \/><\/Suspense><\/LazyBoundary>\} \/>/);
  });

  it('imports maplibre-gl at run time only in src/map/maplibre.ts', () => {
    expect(sources.length).toBeGreaterThan(100); // the glob found the sources, so the scan is not vacuous
    const importers = sources.filter(([, text]) => runtimeImports(text).length > 0).map(([path]) => path);
    expect(importers).toEqual(['/src/map/maplibre.ts']);
    expect(runtimeImports("import type { Map } from 'maplibre-gl';")).toEqual([]);
    expect(runtimeImports("import maplibregl from 'maplibre-gl';\nimport 'maplibre-gl/dist/maplibre-gl.css';")).toEqual(['maplibre-gl', 'maplibre-gl/dist/maplibre-gl.css']);
  });

  it('starts MapLibre with its own worker file, never a blob, and without the RTL plugin (WebAssembly is blocked by the CSP)', () => {
    const lib = read('src/map/maplibre.ts');
    expect(lib).toContain("from 'maplibre-gl/dist/maplibre-gl-worker.mjs?worker&url'");
    expect(lib).toContain('setWorkerUrl(');
    for (const [path, text] of sources) expect(text, path).not.toMatch(/setRTLTextPlugin\(|mapbox-gl-rtl-text/);
    expect(read('package.json')).not.toContain('mapbox-gl-rtl-text');
    expect(read('src/map/load.ts')).toContain("import('./maplibre')");
  });

  it('emits the worker under tech/ and hashes without dashes, so the service worker can match a file\'s older copies', () => {
    const config = read('vite.config.ts');
    expect(config).toMatch(/worker:\s*\{[\s\S]*entryFileNames:\s*MAP_WORKER_FILES/);
    expect(config).toContain("hashCharacters: 'base36'");
    expect(config).toContain("maplibre: ['maplibre-gl'");
    expect(config).toContain('chunkSizeWarningLimit: 1500');
    expect(config).toContain('precacheFiles(walk(outDir))');
    expect(config).toContain('bundleGuard()');
  });

  it('loads the phone\'s map lazily, inside a boundary that never reloads by itself, and MapLibre only through the map\'s loader (0.42.0)', () => {
    const panel = read('src/tech/MapPanel.tsx');
    expect(panel).toContain("lazy(() => import('./TechMap'))");
    expect(panel).toMatch(/<LazyBoundary message="map\.loadFailed" reload=\{false\}><Suspense fallback=\{<MapLoading \/>\}><TechMap \{\.\.\.props\} \/><\/Suspense><\/LazyBoundary>/);
    const statics = sources.filter(([, text]) => /^\s*import\s+(?!type\s)[^;]*from\s*['"](?:\.\/|@\/tech\/)TechMap['"]/m.test(text)).map(([path]) => path);
    expect(statics).toEqual([]);
    const map = read('src/tech/TechMap.tsx');
    expect(map).toContain("from '@/map/load'");
    expect(map).not.toMatch(/['"]@\/map\/maplibre['"]/);
  });

  it('opens the lazy picker dialog inside a boundary that keeps an open form (no automatic reload), and holds the outer form modal\'s Escape while it is open', () => {
    const buttons = read('src/pages/map/PositionButtons.tsx');
    expect(buttons).toMatch(/<LazyBoundary message="map\.notInTab" reload=\{false\} onClose=\{props\.onClose\}><Suspense fallback=\{null\}><Dialog \{\.\.\.props\} \/><\/Suspense><\/LazyBoundary>/);
    // Final review F8: the dialog's Close is pick(false), and the buttons tell the form the picker is shut when they go (picking can't stick).
    expect(buttons).toContain('onClose={() => pick(false)}');
    expect(buttons).toContain('useEffect(() => () => told.current?.(false), []);');
    const forms = read('src/pages/locations/LocationForms.tsx');
    expect(forms.match(/closeOnEscape=\{!picking\}/g)).toHaveLength(2);
    expect(forms.match(/onPicking=\{setPicking\}/g)).toHaveLength(2);
  });
});
