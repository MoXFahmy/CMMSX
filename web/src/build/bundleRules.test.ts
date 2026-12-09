import { readFileSync } from 'node:fs';
import { posix } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

/** 0.42.0 (D19, F1, F8): the source rules that keep MapLibre out of the first page; the bundle guard checks the built result. */
const read = (rel: string) => readFileSync(fileURLToPath(new URL(`../../${rel}`, import.meta.url)), 'utf8');

const sources = Object.entries(
  import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx'], { query: '?raw', import: 'default', eager: true }),
) as [string, string][];

/**
 * The specifiers (matching the regex source `spec`) of a file's import statements that load a module when the code runs: static ones
 * (`import … from`, `import '…'`, `export … from`) and dynamic `import('…')`. `import type` and `export type` are erased and allowed.
 */
const staticImportsOf = (text: string, spec: string) => [
  ...text.matchAll(new RegExp(`^\\s*import\\s+(?!type\\s)[^;'"]*?from\\s*['"](${spec})['"]`, 'gm')),
  ...text.matchAll(new RegExp(`^\\s*import\\s*['"](${spec})['"]`, 'gm')),
  ...text.matchAll(new RegExp(`^\\s*export\\s+(?!type\\s)[^;'"]*?from\\s*['"](${spec})['"]`, 'gm')),
].map((m) => m[1]);
const dynamicImportsOf = (text: string, spec: string) => [...text.matchAll(new RegExp(`\\bimport\\s*\\(\\s*['"](${spec})['"]`, 'g'))].map((m) => m[1]);

/** Import statements that load maplibre-gl (or a file of it) when the code runs; `import type` is erased and allowed. */
const runtimeImports = (text: string) => [...staticImportsOf(text, `maplibre-gl[^'"]*`), ...dynamicImportsOf(text, `maplibre-gl[^'"]*`)];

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

/**
 * 0.43.0 (D2, Review Focus 1): only src/help/shell/ and virtual:cmx-help/meta may load with the first page. So outside src/help/, a static
 * import of help is a shell file or the meta module; the pages, the sheet and the language modules load through import(). Task 2's own
 * build files (src/build/, which run in Node), tests and `import type` are exempt (F21). The bundle guard checks the built result.
 */
const isTest = (path: string) => /\.test\.[^/]+$/.test(path);
// src/test/ holds test-only helpers (such as realAnchors.ts) that only tests import, so they are never bundled.
const exempt = (path: string) => path.startsWith('/src/help/') || path.startsWith('/src/build/') || path.startsWith('/src/test/') || isTest(path);
/** Where an import lands: a /src path for `@/` and relative specifiers, else the specifier itself. */
const target = (path: string, spec: string) =>
  spec.startsWith('@/') ? `/src/${spec.slice(2)}` : spec.startsWith('.') ? posix.normalize(posix.join(posix.dirname(path), spec)) : spec;
const isHelp = (to: string) => to === '/src/help' || to.startsWith('/src/help/');
const helpImportProblems = (path: string, text: string) => staticImportsOf(text, `[^'"]+`)
  .filter((spec) => {
    const to = target(path, spec);
    return (isHelp(to) && !to.startsWith('/src/help/shell/')) || (to.startsWith('virtual:cmx-help/') && to !== 'virtual:cmx-help/meta');
  })
  .map((spec) => `${path} imports ${spec} statically`);
const LANGUAGE_MODULES = 'virtual:cmx-help/(?:en|ar)';

describe('help bundle rules', () => {
  it('imports help statically from outside src/help/ only from src/help/shell/ or virtual:cmx-help/meta', () => {
    expect(sources.length).toBeGreaterThan(100); // the glob found the sources, so the scan is not vacuous
    const problems = sources.filter(([path]) => !exempt(path)).flatMap(([path, text]) => helpImportProblems(path, text));
    expect(problems).toEqual([]);
  });

  it('catches a static import of help code, and lets the shell, meta, types and lazy imports through', () => {
    expect(helpImportProblems('/src/App.tsx', "import HelpPages from './help/HelpPages';")).toEqual(["/src/App.tsx imports ./help/HelpPages statically"]);
    expect(helpImportProblems('/src/pages/assets/AssetPage.tsx', "import {\n  search,\n} from '../../help/search';\nexport { loadHelp } from '@/help/content';\nimport '@/help/print.css';"))
      .toEqual([
        '/src/pages/assets/AssetPage.tsx imports ../../help/search statically',
        '/src/pages/assets/AssetPage.tsx imports @/help/print.css statically',
        '/src/pages/assets/AssetPage.tsx imports @/help/content statically',
      ]);
    expect(helpImportProblems('/src/tech/TechApp.tsx', "import en from 'virtual:cmx-help/en';")).toEqual(['/src/tech/TechApp.tsx imports virtual:cmx-help/en statically']);
    expect(helpImportProblems('/src/App.tsx', [
      "import { HelpButton } from './help/shell/HelpButton';",
      "import { latest } from 'virtual:cmx-help/meta';",
      "import type { Guide } from '@/help/types';",
      "export type { Guide } from '@/help/types';",
      "const HelpPages = lazy(() => import('./help/HelpPages'));",
      "import { pick } from '@/helpers/pick';",
      "import x from './helpful';",
    ].join('\n'))).toEqual([]);
    expect(['/src/build/helpContent.ts', '/src/help/HelpPages.tsx', '/src/pages/x/Page.test.tsx'].map(exempt)).toEqual([true, true, true]);
    expect(exempt('/src/test/realAnchors.ts')).toBe(true);
    expect(exempt('/src/App.tsx')).toBe(false);
  });

  it('imports the two language modules only in src/help/content.ts, once each, as literal dynamic imports (B2)', () => {
    const uses = sources.filter(([path]) => !isTest(path)).flatMap(([path, text]) => [
      ...staticImportsOf(text, LANGUAGE_MODULES).map((spec) => `${path}: static ${spec}`),
      ...dynamicImportsOf(text, LANGUAGE_MODULES).map((spec) => `${path}: import('${spec}')`),
      ...[...text.matchAll(/\bimport\s*\(\s*`virtual:cmx-help\//g)].map(() => `${path}: a template import`),
    ]);
    expect(uses.sort()).toEqual(["/src/help/content.ts: import('virtual:cmx-help/ar')", "/src/help/content.ts: import('virtual:cmx-help/en')"]);
    expect(read('src/help/content.ts')).toContain("lang === 'ar' ? import('virtual:cmx-help/ar') : import('virtual:cmx-help/en')");
  });

  it("App.tsx loads the help pages with lazy(() => import('./help/HelpPages')) and never imports them statically", () => {
    const app = read('src/App.tsx');
    expect(app).toContain("const HelpPages = lazy(() => import('./help/HelpPages'));");
    expect(staticImportsOf(app, `[^'"]*help/HelpPages[^'"]*`)).toEqual([]);
    // D1: the five desktop help routes, each a lazy HelpPages in its own Suspense, inside a LazyBoundary (a tab kept open across a release asks for a file that is gone) and the AppLayout route (so the guard's scan sees them).
    const layout = app.slice(app.indexOf('<Route element={<AppLayout />}>'));
    for (const [path, page] of [['help', 'home'], ['help/new', 'new'], ['help/path/:role', 'path'], ['help/module/:module', 'module'], ['help/:id', 'guide']])
      expect(layout).toContain(`<Route path="${path}" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><HelpPages page="${page}" /></Suspense></LazyBoundary>} />`);
    // The shell (the "?" button, the drawer's loader and the What's new dot) is in the frame every screen loads.
    const frame = read('src/components/AppLayout.tsx');
    expect(frame).toContain('<HelpProvider variant="desktop">');
    expect(frame).toContain('<HelpButton />');
    expect(read('src/help/shell/HelpProvider.tsx')).toContain("lazy(() => import('../HelpDrawer'))");
  });
  it("TechApp.tsx loads the phone help pages with lazy(() => import('@/help/tech/TechHelpPages')) and never imports them statically", () => {
    const tech = read('src/tech/TechApp.tsx');
    expect(tech).toContain("const TechHelpPages = lazy(() => import('@/help/tech/TechHelpPages'));");
    expect(staticImportsOf(tech, `[^'"]*help/tech/[^'"]*`)).toEqual([]);
    // D1: the three phone help routes, each a lazy TechHelpPages in its own Suspense, inside a boundary for a file that fails to load (a
    // phone kept open across a release), before the catch-all route.
    const routes = tech.slice(tech.indexOf('<Routes>'), tech.indexOf('<Route path="*"'));
    for (const [path, page] of [['/tech/help', 'home'], ['/tech/help/new', 'new'], ['/tech/help/:id', 'guide']])
      expect(routes).toContain(`<Route path="${path}" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><TechHelpPages page="${page}" /></Suspense></LazyBoundary>} />`);
    // The phone's help shell: the provider around the ready shell, the header's "?" (F1), and the help sheet loaded on demand.
    expect(tech).toContain('<HelpProvider variant="phone">');
    expect(tech).toContain('<HelpButton phone />');
    expect(read('src/help/shell/HelpProvider.tsx')).toContain("lazy(() => import('../tech/TechHelpSheet'))");
    // Ruling 1: the picture download is reached only through import(), from the sync and the Sync page's row.
    expect(dynamicImportsOf(read('src/tech/useTech.tsx'), '@/help/tech/offline')).toEqual(['@/help/tech/offline']);
    expect(dynamicImportsOf(read('src/help/shell/HelpPicturesRow.tsx'), '@/help/tech/offline')).toEqual(['@/help/tech/offline']);
    const statics = sources.filter(([path]) => !isTest(path) && !path.startsWith('/src/help/tech/'))
      .filter(([path, text]) => staticImportsOf(text, `[^'"]+`).some((spec) => target(path, spec) === '/src/help/tech/offline'));
    expect(statics.map(([path]) => path)).toEqual([]);
  });
});
