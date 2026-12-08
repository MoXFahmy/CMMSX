import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import type { Plugin } from 'vite';
import { validateGuide, validateManifest, validateModules, validatePaths, validateWhatsNew } from '../help/format';
import { newer } from '../help/shell/version';
import { validateWords, type HelpWords } from '../help/words';
import type { Guide, GuideFile, HelpContent, Lang, Manifest, ModuleFile, PathRole, ShotRef, WhatsNewFile, WhatsNewRelease } from '../help/types';

/**
 * 0.43.0 (spec §3): the help content plugin. It reads and checks every help file under src/help/ (guides, modules, paths, synonyms,
 * What's new and the two picture manifests) and serves three virtual modules:
 * - `virtual:cmx-help/en` and `virtual:cmx-help/ar`: one language's text with the other language's titles and keywords, and one import per
 *   picture of that language, so Vite emits the pictures as hashed assets (vite.config.ts sends them to assets/help/); and, as `words`,
 *   that language's help words (words/<lang>.json, B1), so they load with help and never with the first page;
 * - `virtual:cmx-help/meta`: the newest What's new version only, for the dot in the first load (D2).
 * Paths in messages are relative to the help folder, as the Task 1 validators write them ("modules.json", "shots/en.json").
 */
export type HelpSources = {
  guides: { path: string; json: GuideFile }[];
  modules: ModuleFile[];
  paths: Record<PathRole, string[]>;
  synonyms: string[][];
  whatsNew: { name: string; json: WhatsNewFile }[];
  manifests: Record<Lang, Manifest>;
  /** words/en.json and words/ar.json: the help's own labels, without the `help` level. */
  words: Record<Lang, HelpWords>;
};

const LANGS: readonly Lang[] = ['en', 'ar'];
const VIRTUAL_IDS: ReadonlySet<string> = new Set(['virtual:cmx-help/en', 'virtual:cmx-help/ar', 'virtual:cmx-help/meta']);
const RESOLVED_PREFIX = '\0virtual:cmx-help/';
const posixPath = (p: string) => p.split('\\').join('/');
const SEMVER_RE = /^\d+\.\d+\.\d+$/;

/** Every .json file under `dir`, relative to it with forward slashes, sorted; none when `dir` does not exist (git keeps no empty folder). */
function jsonFiles(dir: string): string[] {
  if (!existsSync(dir)) return [];
  const walk = (d: string): string[] => readdirSync(d).flatMap((f) => {
    const p = join(d, f);
    return statSync(p).isDirectory() ? walk(p) : p.endsWith('.json') ? [p] : [];
  });
  return walk(dir).map((p) => posixPath(relative(dir, p))).sort();
}

/** Reads the help folder. A file that cannot be read or parsed becomes a problem naming it, and is left out (or its list is empty). */
export function readHelpSources(helpDir: string): { sources: HelpSources; problems: string[] } {
  const problems: string[] = [];
  const load = <T>(rel: string, fallback: T): T => {
    let text: string;
    try {
      text = readFileSync(join(helpDir, rel), 'utf8');
    } catch (e) {
      problems.push(`${rel}: cannot be read (${(e as NodeJS.ErrnoException).code ?? String(e)})`);
      return fallback;
    }
    try {
      return JSON.parse(text) as T;
    } catch (e) {
      problems.push(`${rel}: is not valid JSON (${(e as Error).message})`);
      return fallback;
    }
  };
  const guides = jsonFiles(join(helpDir, 'guides')).flatMap((f) => {
    const path = `guides/${f}`;
    const json = load<GuideFile | undefined>(path, undefined);
    return json === undefined ? [] : [{ path, json }];
  });
  const whatsNew = jsonFiles(join(helpDir, 'whats-new')).flatMap((name) => {
    const json = load<WhatsNewFile | undefined>(`whats-new/${name}`, undefined);
    return json === undefined ? [] : [{ name, json }];
  });
  const sources: HelpSources = {
    guides,
    modules: load<ModuleFile[]>('modules.json', []),
    paths: load<Record<PathRole, string[]>>('paths.json', { technician: [], engineer: [], storekeeper: [], admin: [] }),
    synonyms: load<string[][]>('synonyms.json', []),
    whatsNew,
    manifests: {
      en: load<Manifest>('shots/en.json', { version: '0.0.0', frozenAt: '', shots: {} }),
      ar: load<Manifest>('shots/ar.json', { version: '0.0.0', frozenAt: '', shots: {} }),
    },
    words: { en: load<HelpWords>('words/en.json', {}), ar: load<HelpWords>('words/ar.json', {}) },
  };
  return { sources, problems };
}

/** synonyms.json: an array of word groups, each an array of non-empty words. */
function synonymProblems(v: unknown): string[] {
  if (!Array.isArray(v)) return ['synonyms.json: is not an array of word groups'];
  return v.flatMap((group: unknown, i) => (!Array.isArray(group)
    ? [`synonyms.json: [${i}] is not an array of words`]
    : group.flatMap((w: unknown, j) => (typeof w === 'string' && w.trim() !== '' ? [] : [`synonyms.json: [${i}][${j}] is empty`]))));
}

/**
 * Every problem with the help files: Task 1's checks of each file, and one guide id used by two files (the build needs ids to be unique).
 * The rules across files (related, paths, modules and routes point at what exists) are the guard's (Task 10, checkLinks).
 */
export function validateHelp(s: HelpSources): string[] {
  const problems: string[] = [];
  const firstPath = new Map<string, string>();
  for (const g of s.guides) {
    problems.push(...validateGuide(g.json, g.path));
    const id = (g.json as { id?: unknown } | null)?.id;
    if (typeof id !== 'string') continue;
    const first = firstPath.get(id);
    if (first !== undefined) problems.push(`${g.path}: id '${id}' is also used by ${first}`);
    else firstPath.set(id, g.path);
  }
  problems.push(...validateModules(s.modules), ...validatePaths(s.paths), ...synonymProblems(s.synonyms));
  for (const w of s.whatsNew) problems.push(...validateWhatsNew(w.json, `whats-new/${w.name}`));
  for (const lang of LANGS) problems.push(...validateManifest(s.manifests[lang], lang));
  problems.push(...validateWords(s.words));
  return problems;
}

/** The object without its undefined fields, so the module and toContent hold the same keys. */
const compact = <T extends object>(o: T): T => Object.fromEntries(Object.entries(o).filter(([, v]) => v !== undefined)) as T;

/** One language's content. `url` gives a picture's address from its manifest `file`, or null when there is no picture to show. */
function buildContent(s: HelpSources, lang: Lang, url: (file: string) => string | null): HelpContent {
  const other: Lang = lang === 'en' ? 'ar' : 'en';
  const shots = s.manifests[lang].shots;
  // B14: a step without a manifest entry has no picture (null); an entry whose file is not there yet has url null. Neither fails the build.
  // Content size (110 KB gzip per language): a step carries only the box of its own anchor (the one help/overlay.ts reads), not every
  // anchor of the shot; a step with no anchor, or an anchor with no box, gets {} (the overlay then shows no frame, as before).
  const shotRef = (guideId: string, shotId: string | null, anchor: string | undefined): ShotRef | null => {
    const key = `${guideId}/${shotId}`;
    if (shotId === null || !Object.prototype.hasOwnProperty.call(shots, key)) return null;
    const e = shots[key];
    const own = anchor !== undefined && Object.prototype.hasOwnProperty.call(e.boxes, anchor) ? { [anchor]: e.boxes[anchor] } : {};
    return { url: url(e.file), w: e.w, h: e.h, scale: e.scale, boxes: own };
  };
  const guides = [...s.guides].map((x) => x.json).sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0)).map((g): Guide => compact({
    id: g.id, kind: g.kind, device: g.device, module: g.module, roles: g.roles, since: g.since, routes: g.routes, permissions: g.permissions,
    offline: g.offline, doItNow: g.doItNow,
    title: g.title[lang], summary: g.summary[lang], keywords: g.keywords[lang], other: { title: g.title[other], keywords: g.keywords[other] },
    steps: g.steps.map((st) => compact({ text: st.text[lang], anchor: st.anchor, note: st.note, shot: shotRef(g.id, st.shot, st.anchor) })),
    related: g.related,
  }));
  const modules = s.modules.map((m) => compact({ key: m.key, icon: m.icon, title: m.title[lang], text: m.text[lang], anyOf: m.anyOf, other: { title: m.title[other] } }));
  const whatsNew = s.whatsNew.map((w) => w.json)
    .sort((a, b) => (newer(a.version, b.version) ? -1 : newer(b.version, a.version) ? 1 : 0))
    .map((w): WhatsNewRelease => ({
      version: w.version, date: w.date,
      items: w.items.map((it) => compact({ roles: it.roles, title: it.title[lang], text: it.text[lang], guide: it.guide })),
    }));
  return { lang, guides, modules, paths: s.paths, synonyms: s.synonyms, whatsNew };
}

/** The content `languageModule` serializes, with every picture url null (for search over the real guides, and the guard). */
export function toContent(s: HelpSources, lang: Lang): HelpContent {
  return buildContent(s, lang, () => null);
}

/** Marks a picture's import name inside the JSON; JSON.stringify writes the NUL as the six characters \u0000, which no guide text gives. */
const MARK = '\0help-picture:';
const MARKED = /"\\u0000help-picture:(p\d+)"/g;

/**
 * The ES module of one language: an import per existing picture of that language, that language's help words (`words`), then the content
 * with those imports as urls.
 */
export function languageModule(s: HelpSources, lang: Lang, shotsDir: string): string {
  const imports = new Map<string, string>();
  const content = buildContent(s, lang, (file) => {
    const path = posixPath(join(shotsDir, lang, file));
    if (!existsSync(path)) return null;
    let name = imports.get(path);
    if (name === undefined) {
      name = `p${imports.size}`;
      imports.set(path, name);
    }
    return `${MARK}${name}`;
  });
  const body = JSON.stringify(content).replace(MARKED, '$1');
  return [
    ...[...imports].map(([path, name]) => `import ${name} from ${JSON.stringify(path)};`),
    `export const words = ${JSON.stringify(s.words[lang])};`,
    `export default ${body};`, '',
  ].join('\n');
}

/** `export const latest = '<the newest What's new version, or empty>';`, compared as numbers (D29). */
export function metaModule(s: HelpSources): string {
  const latest = s.whatsNew
    .map((w) => (w.json as { version?: unknown } | null)?.version)
    .filter((v): v is string => typeof v === 'string' && SEMVER_RE.test(v))
    .reduce((best, v) => (newer(v, best) ? v : best), '');
  return `export const latest = '${latest}';\n`;
}

/**
 * The Vite plugin. The production build stops on any problem; the dev server and Vitest (which loads vite.config.ts) only warn, so an
 * unfinished guide breaks neither (F22): the readHelpSources test over the real folder is the test-time gate.
 */
export function helpContent(opts: { helpDir?: string } = {}): Plugin {
  const helpDir = opts.helpDir ?? fileURLToPath(new URL('../help', import.meta.url));
  const shotsDir = join(helpDir, 'shots');
  let command: 'build' | 'serve' = 'serve';
  let root = process.cwd();
  let current: { sources: HelpSources; problems: string[] } | null = null;
  const state = () => {
    if (current === null) {
      const r = readHelpSources(helpDir);
      current = { sources: r.sources, problems: [...r.problems, ...validateHelp(r.sources)] };
    }
    return current;
  };
  const report = (problems: string[]) =>
    `help content in ${posixPath(relative(root, helpDir)) || '.'}: ${problems.length} ${problems.length === 1 ? 'problem' : 'problems'}\n${problems.join('\n')}`;

  return {
    name: 'help-content',
    configResolved(config) {
      command = config.command;
      root = config.root;
    },
    buildStart() {
      current = null;
      const { problems } = state();
      if (problems.length === 0) return;
      if (command === 'build') this.error(report(problems));
      this.warn(report(problems));
    },
    resolveId(id) {
      return VIRTUAL_IDS.has(id) ? `\0${id}` : null;
    },
    load(id) {
      if (!id.startsWith(RESOLVED_PREFIX)) return null;
      const name = id.slice(RESOLVED_PREFIX.length);
      const { sources, problems } = state();
      if (name === 'meta') return metaModule(sources);
      if (name !== 'en' && name !== 'ar') return null;
      // Only reachable in the dev server (the build stopped in buildStart): no language module is made from files with problems.
      if (problems.length > 0) this.error(report(problems));
      return languageModule(sources, name, shotsDir);
    },
    configureServer(server) {
      const dir = `${posixPath(helpDir)}/`;
      server.watcher.add(helpDir);
      const changed = (file: string) => {
        const f = posixPath(file);
        if (!f.startsWith(dir) || !/\.(json|webp)$/.test(f)) return;
        current = null;
        for (const id of VIRTUAL_IDS) {
          const mod = server.moduleGraph.getModuleById(`\0${id}`);
          if (mod) server.moduleGraph.invalidateModule(mod);
        }
        server.ws.send({ type: 'full-reload' });
      };
      server.watcher.on('add', changed).on('change', changed).on('unlink', changed);
    },
  };
}
