import { matchPath } from 'react-router';
import { MENU_MODULES } from '@/components/menuModules';
import { ARABIC_MIN_SHARE, arabicShare } from './arabic';
import { ANCHOR_ACTIONS, PATH_ROLES, validateAllowlist, validateWhatsNew } from './format';
import type { HelpWords } from './words';
import type { AllowEntry, Bi, GuideFile, Lang, Manifest, ModuleFile, PathRole, WhatsNewFile } from './types';

/**
 * The help guard (0.43.0, spec §11): pure checks over the help content and the app's source. Each function takes its inputs and returns
 * its messages, so help.test.ts runs them over the real files and over planted input (the proofs), and shots.test.ts runs the picture
 * checks. Only tests import this file; it never reaches the app's bundle.
 *
 * Positions in messages count from 1 ("step 2", "action 3", "item 2"), as a reader counts them.
 */

/** D7: the kept-Latin words of the 70 % Arabic rule. One list, arabic.ts's (arabic.test.ts checks it against the C# KeptLatin). */
export { KEPT_LATIN } from './arabic';

/** The help pictures' total budget, in MB of 1024 × 1024 bytes (the capture's `TOTAL_BUDGET_MB`, which help.test.ts pins); 60 from 0.44.0 (E19). */
export const PICTURE_BUDGET_MB = 60;
/** The largest help picture, in KB of 1024 bytes (the capture's WebP `maxBytes`, which help.test.ts pins). */
export const MAX_PICTURE_KB = 150;
/** D27: the modules beyond the menu's 17, in this order after them. */
export const EXTRA_MODULES = ['failure-modes', 'asset-health', 'permits', 'maps', 'settings', 'account', 'tech', 'help'] as const;
/** D6: the reason of every desktop screen Help 2 writes the guide for. */
export const HELP2_REASON = 'Help 2 (0.44.0) writes the guide for this screen.';
/** D6: the reason of a technician screen a later Help 1 guide task covers; Task 15 asserts none is left. */
export const HELP1_REASON = 'Help 1 guide task writes the guide for this screen.';

const ARABIC_LETTER = /\p{Script=Arabic}/u;
const LABEL = /\[\[([a-zA-Z0-9_.-]+)\]\]/g;
const MB = 1024 * 1024;

// ---------------------------------------------------------------------------------------------------------------------------------------
// Group 1: the screens

type RouteNode = { attrs: string; children: RouteNode[] };

/** The index just past the `>` that ends the tag opened at `start`, read with `{}` balanced and strings skipped. -1 when it never ends. */
function tagEnd(src: string, start: number): number {
  let depth = 0;
  for (let i = start; i < src.length; i++) {
    const c = src[i];
    if (c === '"' || c === "'" || c === '`') {
      for (i++; i < src.length && src[i] !== c; i++) if (src[i] === '\\') i++;
      continue;
    }
    if (c === '{') depth++;
    else if (c === '}') depth--;
    else if (c === '>' && depth === 0) return i + 1;
  }
  return -1;
}

/** Every `<Route>` element of a source file, as trees: an element's children are the routes written between its tags. */
function routeTrees(src: string): RouteNode[] {
  const roots: RouteNode[] = [];
  const stack: RouteNode[] = [];
  const add = (n: RouteNode) => (stack.length ? stack[stack.length - 1].children : roots).push(n);
  let inside = 0; // the end of the last opening tag: a <Route> written inside an attribute (element={…}) is that tag's, not a child
  for (const m of src.matchAll(/<Route(?=[\s/>])|<\/Route\s*>/g)) {
    if (m.index < inside) continue;
    if (m[0].startsWith('</')) {
      if (!stack.pop()) throw new Error(`A </Route> at ${m.index} closes no <Route>`);
      continue;
    }
    const end = tagEnd(src, m.index + m[0].length);
    if (end < 0) throw new Error(`The <Route> at ${m.index} never ends`);
    const attrs = src.slice(m.index + m[0].length, end - 1);
    const node: RouteNode = { attrs, children: [] };
    inside = end;
    add(node);
    if (!attrs.trimEnd().endsWith('/')) stack.push(node);
  }
  if (stack.length) throw new Error('A <Route> is never closed');
  return roots;
}

/**
 * The attributes with everything inside `{…}` blanked (same length), so a search finds the element's own attributes and never one of the
 * elements its props hold (`element={<Navigate to="/" />}`). Strings at the top level stay: they are attribute values.
 */
function ownAttributes(attrs: string): string {
  let out = '';
  let depth = 0;
  for (let i = 0; i < attrs.length; i++) {
    const c = attrs[i];
    if (c === '"' || c === "'" || c === '`') {
      let j = i + 1;
      for (; j < attrs.length && attrs[j] !== c; j++) if (depth > 0 && attrs[j] === '\\') j++;
      j = Math.min(j, attrs.length - 1);
      out += depth > 0 ? ' '.repeat(j - i + 1) : attrs.slice(i, j + 1);
      i = j;
      continue;
    }
    if (c === '{') depth++;
    out += depth > 0 && !(depth === 1 && c === '{') ? ' ' : c;
    if (c === '}') depth--;
  }
  return out;
}

/** A route's `path`, `undefined` without one; a path that is not one string literal throws, since the scan could not read it. */
function pathOf(attrs: string): string | undefined {
  const at = /(?<![\w-])path\s*=/.exec(ownAttributes(attrs));
  if (!at) return undefined;
  const m = /^path\s*=\s*(?:"([^"]*)"|'([^']*)'|\{\s*(?:'([^']*)'|"([^"]*)")\s*\})/.exec(attrs.slice(at.index));
  if (!m) throw new Error(`A route path is not one string literal: ${attrs.trim()}`);
  return m.slice(1).find((g) => g !== undefined)!;
}

const isIndex = (attrs: string) => /(?<![\w-])index(?![\w-])/.test(ownAttributes(attrs)) && !/(?<![\w-])index\s*=\s*\{\s*false\s*\}/.test(attrs);
/** The `<AppLayout />` route: its own `element` attribute holds `<AppLayout`. */
const isLayout = (attrs: string) => {
  const at = /(?<![\w-])element\s*=/.exec(ownAttributes(attrs));
  return !!at && /^element\s*=\s*\{\s*<AppLayout\b/.test(attrs.slice(at.index));
};
const join = (parent: string, child: string) => (child.startsWith('/') ? child : `${parent.replace(/\/+$/, '')}/${child}`);

/** The string literals of the first `const <name> = [ … ]` in a source file. */
function constArray(src: string, name: string): string[] {
  const body = new RegExp(`const ${name}\\s*=\\s*\\[([^\\]]*)\\]`).exec(src)?.[1] ?? '';
  return [...body.matchAll(/'([^']+)'|"([^"]+)"/g)].map((m) => m[1] ?? m[2]);
}

/** The tab values of each `:tab` page, read from its source (B3–B5); a list that reads empty throws, so no screen goes missing quietly. */
function tabLists(tabs: { pm: string; inventory: string; purchasing: string; settings: string }): Record<string, string[]> {
  const settingsBody = /const tabs\s*=\s*\[([\s\S]*?)\]\s*\.filter/.exec(tabs.settings)?.[1] ?? '';
  const lists: Record<string, string[]> = {
    '/pm': constArray(tabs.pm, 'TABS'),
    '/inventory': constArray(tabs.inventory, 'TABS'),
    '/purchasing': [...tabs.purchasing.matchAll(/<Tabs\.Tab\b[^>]*?\bvalue=(?:"([^"]+)"|'([^']+)'|\{\s*'([^']+)'\s*\})/g)].map((m) => m[1] ?? m[2] ?? m[3]),
    '/settings': [...settingsBody.matchAll(/\bvalue:\s*(?:'([^']+)'|"([^"]+)")/g)].map((m) => m[1] ?? m[2]),
  };
  for (const [page, values] of Object.entries(lists)) if (values.length === 0) throw new Error(`No tab values were read for ${page}`);
  return lists;
}

/**
 * Every screen of the app (spec §11.1, B3–B5): the routes inside the `AppLayout` route of App.tsx and the routes of TechApp.tsx, each
 * joined to its parents. An index route is its parent's path; `*` is not a screen; `pm/:tab`, `inventory/:tab` and `purchasing/:tab` become
 * one screen per tab, and `settings/*` one per entry of SettingsPage's `tabs` array (B5). Any other `:param` or splat stays as written, so
 * it needs a guide or an allowlist entry like any screen. Sorted, unique, each starting with `/`.
 */
export function screensOf(app: string, tech: string, tabs: { pm: string; inventory: string; purchasing: string; settings: string }): string[] {
  const lists = tabLists(tabs);
  const out = new Set<string>();
  const walk = (nodes: RouteNode[], parent: string) => {
    for (const n of nodes) {
      const path = pathOf(n.attrs);
      const full = path === undefined ? parent : join(parent, path);
      if (isIndex(n.attrs)) out.add(parent === '' ? '/' : parent);
      else if (path !== undefined && path !== '*') {
        const tab = /^(.*)\/:tab$/.exec(full);
        const splat = /^(.*)\/\*$/.exec(full);
        if (tab && lists[tab[1]]) for (const v of lists[tab[1]]) out.add(`${tab[1]}/${v}`);
        else if (splat && splat[1] === '/settings') for (const v of lists['/settings']) out.add(`/settings/${v}`);
        else out.add(full);
      }
      walk(n.children, full);
    }
  };
  const find = (nodes: RouteNode[]): RouteNode | undefined => {
    for (const n of nodes) {
      if (isLayout(n.attrs)) return n;
      const inner = find(n.children);
      if (inner) return inner;
    }
    return undefined;
  };
  const layout = find(routeTrees(app));
  if (!layout) throw new Error('App.tsx has no <Route element={<AppLayout />}>');
  const layoutPath = pathOf(layout.attrs);
  walk(layout.children, layoutPath === undefined ? '' : join('', layoutPath));
  const techRoutes = routeTrees(tech);
  if (techRoutes.length === 0) throw new Error('TechApp.tsx has no <Route>');
  walk(techRoutes, '');
  for (const s of out) if (!s.startsWith('/')) throw new Error(`Screen ${s} does not start with /`);
  return [...out].sort();
}

const goodReason = (r: unknown) => typeof r === 'string' && [...r.trim()].length >= 15 && /\S\s+\S/.test(r.trim());

/**
 * Each screen has a guide (a guide's `routes` holds it) or an allowlist entry; each allowlist entry is for a screen that exists and has no
 * guide, with a reason of at least 15 characters and a space. The allowlist's shape (screens as paths, each once) is `validateAllowlist`'s.
 */
export function checkScreens(screens: string[], guides: GuideFile[], allowlist: AllowEntry[]): string[] {
  const out = [...validateAllowlist(allowlist)];
  const covered = new Set(guides.flatMap((g) => g.routes));
  const entries = (Array.isArray(allowlist) ? allowlist : []).filter((e) => e && typeof e === 'object' && typeof e.screen === 'string');
  const allowed = new Set(entries.map((e) => e.screen));
  const known = new Set(screens);
  for (const s of screens) if (!covered.has(s) && !allowed.has(s)) out.push(`Screen ${s} has no guide. Add one, or an allowlist entry with a reason.`);
  for (const e of entries) {
    if (covered.has(e.screen)) out.push(`Allowlist entry ${e.screen} is stale: the screen has a guide now.`);
    else if (!known.has(e.screen)) out.push(`Allowlist entry ${e.screen} is stale: the screen no longer exists.`);
    if (!goodReason(e.reason)) out.push(`Allowlist entry ${e.screen} needs a reason of at least 15 characters with a space.`);
  }
  return out;
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// Group 2: the routes

/** A path the router would see: no query or hash, and each `{fixture}` placeholder of a capture path as one segment. */
const pathname = (p: string) => p.split(/[?#]/)[0].replace(/\{[^}/]*\}/g, 'x');
const matchesScreen = (screens: string[], p: string) => screens.some((s) => matchPath({ path: s, end: true }, pathname(p)) !== null);

/**
 * P14: pages outside AppLayout, so not screens, that a capture may still open to picture them: the print sheets and the labels page. A
 * guide never names one as its route or its doItNow.
 */
export const CAPTURE_ONLY_PAGES: readonly string[] = Object.freeze(['/work-orders/:id/print', '/permits/:id/print', '/purchasing/orders/:id/print', '/labels']);

/**
 * Each guide route is a screen, written as the screen is; `doItNow` matches a screen. The capture's `start` and each `goto` must match a
 * screen too (a stricter rule than the spec's: a capture that opens no screen fails only when it runs, after the release work is done), or
 * one of the capture-only pages.
 */
export function checkRoutes(screens: string[], guides: GuideFile[]): string[] {
  const known = new Set(screens);
  const capturable = [...screens, ...CAPTURE_ONLY_PAGES];
  const out: string[] = [];
  for (const g of guides) {
    for (const r of g.routes) if (!known.has(r)) out.push(`${g.id}: route ${r} is not a screen.`);
    if (g.doItNow !== undefined && !matchesScreen(screens, g.doItNow)) out.push(`${g.id}: doItNow ${g.doItNow} matches no screen.`);
    if (!matchesScreen(capturable, g.capture.start)) out.push(`${g.id}: capture start ${g.capture.start} matches no screen.`);
    for (const shot of g.capture.shots) {
      shot.do.forEach((a, j) => {
        if (a[0] === 'goto' && !matchesScreen(capturable, a[1])) out.push(`${g.id} shot ${shot.id} action ${j + 1}: goto ${a[1]} matches no screen.`);
      });
    }
  }
  return out;
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// Group 3: the anchors

/** "2 and 3", "2, 3 and 4". */
const numberList = (n: number[]) => (n.length === 1 ? `${n[0]}` : `${n.slice(0, -1).join(', ')} and ${n[n.length - 1]}`);

/**
 * Two steps of one shot that box one anchor draw one box over the other, so the lower step's number is hidden (picture fix 1, S2). Each
 * step boxes the control it names, or names no anchor when it only explains.
 */
function sharedBoxes(g: GuideFile): string[] {
  const steps = new Map<string, { shot: string; anchor: string; n: number[] }>();
  g.steps.forEach((s, i) => {
    if (s.shot === null || s.shot === undefined || s.anchor === undefined) return;
    const key = `${s.shot}\u0000${s.anchor}`;
    const at = steps.get(key) ?? { shot: s.shot, anchor: s.anchor, n: [] };
    at.n.push(i + 1);
    steps.set(key, at);
  });
  return [...steps.values()].filter((x) => x.n.length > 1)
    .map((x) => `${g.id} steps ${numberList(x.n)}: shot ${x.shot} boxes anchor ${x.anchor} for each of them; box each step's own control, or name no anchor on a step that only explains.`);
}

/**
 * Each anchor a step, a capture action or a `region:` crop names is in the source (`found`, from anchors.ts `anchorsIn`); each anchor
 * appears once in the whole source (D3); each `data-help` is one literal (`nonLiteral`, from `nonLiteralAnchors`); no two steps of one shot
 * box the same anchor (`sharedBoxes`).
 */
export function checkAnchors(guides: GuideFile[], found: Map<string, string[]>, nonLiteral: string[]): string[] {
  const out: string[] = [];
  for (const g of guides) {
    g.steps.forEach((s, i) => {
      if (s.anchor !== undefined && !found.has(s.anchor)) out.push(`${g.id} step ${i + 1}: anchor ${s.anchor} is not in the source.`);
    });
    for (const shot of g.capture.shots) {
      shot.do.forEach((a, j) => {
        const anchor = (a as readonly unknown[])[1];
        if (ANCHOR_ACTIONS.has(a[0]) && typeof anchor === 'string' && !found.has(anchor)) out.push(`${g.id} shot ${shot.id} action ${j + 1}: anchor ${anchor} is not in the source.`);
      });
      const region = shot.crop?.startsWith('region:') ? shot.crop.slice('region:'.length) : undefined;
      if (region !== undefined && !found.has(region)) out.push(`${g.id} shot ${shot.id} crop: anchor ${region} is not in the source.`);
    }
  }
  for (const g of guides) out.push(...sharedBoxes(g));
  for (const [anchor, paths] of [...found].sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))) {
    if (paths.length > 1) out.push(`Anchor ${anchor} appears ${paths.length} times in the source (${[...new Set(paths)].join(', ')}); each anchor must be unique.`);
  }
  for (const at of nonLiteral) out.push(`${at}: data-help must be a literal string.`);
  return out;
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// Groups 4, 5 and 7: languages, labels and words

/** One text of the content: where it is (`at`, the message prefix), what it is (`field`, for "missing in") and its two languages. */
type Text = { owner: string; field: string; at: string; bi: Partial<Bi> | undefined };

const guideTexts = (g: GuideFile): Text[] => [
  { owner: g.id, field: 'title', at: `${g.id} title`, bi: g.title },
  { owner: g.id, field: 'summary', at: `${g.id} summary`, bi: g.summary },
  ...g.steps.map((s, i) => ({ owner: g.id, field: `step ${i + 1} text`, at: `${g.id} step ${i + 1}`, bi: s.text })),
];
const moduleTexts = (m: ModuleFile): Text[] => (['title', 'text'] as const).map((f) => ({ owner: `Module ${m.key}`, field: f, at: `Module ${m.key} ${f}`, bi: m[f] }));
const whatsNewTexts = (w: WhatsNewFile): Text[] => w.items.flatMap((it, i) => (['title', 'text'] as const).map((f) => {
  const owner = `What's new ${w.version} item ${i + 1}`;
  return { owner, field: f, at: `${owner} ${f}`, bi: it[f] };
}));
const allTexts = (guides: GuideFile[], modules: ModuleFile[], whatsNew: WhatsNewFile[]) => [
  ...guides.flatMap(guideTexts), ...modules.flatMap(moduleTexts), ...whatsNew.flatMap(whatsNewTexts),
];
const isEmpty = (s: unknown) => typeof s !== 'string' || s.trim() === '';
const LANG_NAME: Record<Lang, string> = { en: 'English', ar: 'Arabic' };

/** The share rule for one Arabic text: null when it passes (70 % or more Arabic letters, or no letters left). */
function mostlyEnglish(at: string, text: string): string | null {
  const share = arabicShare(text);
  return share !== null && share < ARABIC_MIN_SHARE ? `${at}: the Arabic is mostly English (${Math.floor(share * 100)} % Arabic letters).` : null;
}

/**
 * Every title, summary, keyword and step text of a guide, and every title and text of `modules.json` and What's new, has both languages;
 * the Arabic is at least 70 % Arabic letters after the label tokens, `**` and the kept-Latin words (D7); the English has no Arabic letter.
 * Keywords are judged one by one ("keyword 2"), so one English keyword cannot hide among Arabic ones.
 */
export function checkLanguages(guides: GuideFile[], modules: ModuleFile[], whatsNew: WhatsNewFile[]): string[] {
  const out: string[] = [];
  /** The script rules of one text: Arabic letters in the Arabic (an empty Arabic is the missing rule's), none in the English. */
  const script = (t: Text) => {
    const ar = t.bi?.ar, en = t.bi?.en;
    if (typeof ar === 'string' && ar.trim() !== '') { const m = mostlyEnglish(t.at, ar); if (m) out.push(m); }
    if (typeof en === 'string' && ARABIC_LETTER.test(en)) out.push(`${t.at}: the English contains Arabic letters.`);
  };
  const judge = (t: Text) => {
    for (const lang of ['en', 'ar'] as const) if (isEmpty(t.bi?.[lang])) out.push(`${t.owner}: ${LANG_NAME[lang]} missing in ${t.field}.`);
    script(t);
  };
  for (const g of guides) {
    const [title, summary, ...steps] = guideTexts(g);
    judge(title);
    judge(summary);
    // The two keyword lists are not pairs (either may be longer), so "missing" is judged per list and the script rules per keyword.
    for (const lang of ['en', 'ar'] as const) {
      const list = g.keywords?.[lang];
      if (!Array.isArray(list) || list.length === 0 || list.some(isEmpty)) out.push(`${g.id}: ${LANG_NAME[lang]} missing in keywords.`);
    }
    const en = g.keywords?.en ?? [], ar = g.keywords?.ar ?? [];
    for (let i = 0; i < Math.max(en.length, ar.length); i++) script({ owner: g.id, field: 'keywords', at: `${g.id} keyword ${i + 1}`, bi: { en: en[i], ar: ar[i] } });
    steps.forEach(judge);
  }
  for (const t of [...modules.flatMap(moduleTexts), ...whatsNew.flatMap(whatsNewTexts)]) judge(t);
  return out;
}

const isTree = (v: unknown): v is Record<string, unknown> => !!v && typeof v === 'object' && !Array.isArray(v);

/**
 * A locale file with the help words added under `help`, the way registerWords.ts adds them in the browser (deep, never overwriting a key
 * the locale already has). checkLabels resolves label tokens against this.
 */
export function withHelpWords(locale: Record<string, unknown>, words: HelpWords): Record<string, unknown> {
  const merge = (into: Record<string, unknown>, from: Record<string, unknown>): Record<string, unknown> => {
    const out: Record<string, unknown> = { ...into };
    for (const [k, v] of Object.entries(from)) {
      if (!(k in out)) out[k] = v;
      else if (isTree(out[k]) && isTree(v)) out[k] = merge(out[k] as Record<string, unknown>, v);
    }
    return out;
  };
  return merge(locale, { help: words });
}

const lookup = (tree: Record<string, unknown>, key: string): unknown => key.split('.').reduce<unknown>((at, k) => (isTree(at) ? at[k] : undefined), tree);

/**
 * Each `[[key]]` label in the content (every title, summary and step text, every `modules.json` and What's new title and text, and, E41,
 * every `fill` and `select` text, a string or each side of a `{ en, ar }`) is a text in both locale files, without a `{{placeholder}}` a
 * token cannot fill. `en` and `ar` are the locale files with the help words added (`withHelpWords`). Tokens of either language are checked
 * against both files.
 */
export function checkLabels(guides: GuideFile[], modules: ModuleFile[], whatsNew: WhatsNewFile[], en: Record<string, unknown>, ar: Record<string, unknown>): string[] {
  const out = new Set<string>();
  const files: [string, Record<string, unknown>][] = [['en.json', en], ['ar.json', ar]];
  const scan = (at: string, text: unknown) => {
    if (typeof text !== 'string') return;
    for (const m of text.matchAll(LABEL)) {
      for (const [name, tree] of files) {
        const v = lookup(tree, m[1]);
        if (typeof v !== 'string') out.add(`${at}: label ${m[1]} is not in ${name}.`);
        else if (/\{\{/.test(v)) out.add(`${at}: label ${m[1]} has a placeholder, which a label token cannot fill.`);
      }
    }
  };
  for (const t of allTexts(guides, modules, whatsNew)) { scan(t.at, t.bi?.en); scan(t.at, t.bi?.ar); }
  for (const g of guides) {
    for (const shot of g.capture.shots) {
      shot.do.forEach((a, j) => {
        if (a[0] !== 'fill' && a[0] !== 'select') return;
        const at = `${g.id} shot ${shot.id} action ${j + 1}`;
        const text = a[2];
        if (typeof text === 'string') scan(at, text);
        else if (text && typeof text === 'object') { scan(at, text.en); scan(at, text.ar); }
      });
    }
  }
  return [...out];
}

const BANNED = ['just', 'simply', 'easy', 'obviously', 'please'] as const;
const CLICK = /\bclick(?:s|ed|ing)?\b/i;
const TAP = /\btap(?:s|ped|ping)?\b/i;
/** D4's segment starts (permit, lockout, safety), plus `lock-out`, an addition to D4. */
const SAFETY_SEGMENT = /^(?:permit|lockout|lock-out|safety)/;
/** The words of a text, without its label tokens (a key is not a word the reader sees) and `**` marks. */
const plain = (s: unknown) => (typeof s === 'string' ? s.replace(/\[\[[^\]]*\]\]/g, ' ').replace(/\*\*/g, ' ') : '');

/**
 * The writing rules the guard can see (spec §11.7, §12.3, §12.6) in each title, summary and step: no "click" (phone guides say "Tap";
 * desktop guides "Select" or "Press", §12.3); no "tap" in a desktop guide (P3, Help 2: whole words, any case, tap, taps, tapped, tapping);
 * none of just, simply, easy, obviously or please (whole words, any case); no "انقر" in the Arabic (phone "اضغط"; desktop "اضغط" or "اختر").
 * And D4 with D27: a step whose anchor has a segment starting with permit, lockout or safety, and every step of a `permits` guide, carries a
 * `warning` note. `lock-out` (hyphenated) is an addition to D4, whose list is permit, lockout, safety, or module permits. The desktop
 * "click" and "انقر" rules are stricter than §11.7, which names the phone only; §12.3 bans both everywhere.
 */
export function checkWords(guides: GuideFile[]): string[] {
  const out: string[] = [];
  for (const g of guides) {
    const phone = g.device === 'phone';
    for (const t of guideTexts(g)) {
      const en = plain(t.bi?.en), ar = plain(t.bi?.ar);
      if (CLICK.test(en)) out.push(phone ? `${t.at}: phone English says "click"; use "Tap".` : `${t.at}: English says "click"; use "Select" or "Press".`);
      if (!phone && TAP.test(en)) out.push(`${t.at}: English says "tap"; use "Select" or "Press".`);
      for (const w of BANNED) if (new RegExp(`\\b${w}\\b`, 'i').test(en)) out.push(`${t.at}: "${w}" is not used in guides.`);
      if (ar.includes('انقر')) out.push(phone ? `${t.at}: Arabic phone text says "انقر"; use "اضغط".` : `${t.at}: Arabic text says "انقر"; use "اضغط" or "اختر".`);
    }
    g.steps.forEach((s, i) => {
      const safety = g.module === 'permits' || (s.anchor ?? '').split('.').some((seg) => SAFETY_SEGMENT.test(seg));
      if (safety && s.note !== 'warning') out.push(`${g.id} step ${i + 1}: a permit, lock-out or safety step needs a warning note.`);
    });
  }
  return out;
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// Groups 8 and 9: links and What's new

/**
 * The links across files (spec §11.8; preflight row 27 makes this their one owner): `related`, `paths.json` and What's new `guide` ids
 * name guides that exist; every path role has a `start` guide holding it; each module of `modules.json` is a menu module or one of the
 * extras (D27); each guide's module is in `modules.json`; each capture fixture is in fixtures.json. One guide id used by two files stays
 * with `validateHelp` (helpContent.ts), because the build cannot run without unique ids.
 */
export function checkLinks(guides: GuideFile[], paths: Record<PathRole, string[]>, modules: ModuleFile[], whatsNew: WhatsNewFile[], fixtureNames: string[]): string[] {
  const out: string[] = [];
  const ids = new Set(guides.map((g) => g.id));
  for (const g of guides) for (const r of g.related) if (!ids.has(r)) out.push(`${g.id}: related guide ${r} does not exist.`);
  for (const role of Object.keys(paths) as PathRole[]) for (const id of paths[role] ?? []) if (!ids.has(id)) out.push(`paths.json ${role}: guide ${id} does not exist.`);
  for (const w of whatsNew) {
    w.items.forEach((it, i) => { if (it.guide !== undefined && !ids.has(it.guide)) out.push(`What's new ${w.version} item ${i + 1}: guide ${it.guide} does not exist.`); });
  }
  for (const role of PATH_ROLES) if (!guides.some((g) => g.kind === 'start' && g.roles.includes(role))) out.push(`Role ${role} has no start guide.`);
  const allowed = new Set<string>([...MENU_MODULES.map((m) => m.key), ...EXTRA_MODULES]);
  for (const m of modules) if (!allowed.has(m.key)) out.push(`Module ${m.key} is neither a menu module nor an extra.`);
  const moduleKeys = new Set(modules.map((m) => m.key));
  const fixtures = new Set(fixtureNames);
  for (const g of guides) {
    if (!moduleKeys.has(g.module)) out.push(`${g.id}: module ${g.module} is not in modules.json.`);
    for (const f of Object.values(g.capture.fixtures ?? {})) if (!fixtures.has(f)) out.push(`${g.id}: fixture ${f} is not in fixtures.json.`);
  }
  return out;
}

/** The guide marks What's new cannot show: WhatsNewList.tsx and HelpDrawer.tsx render an item's title and text as plain text. */
const WHATS_NEW_MARKS = ['**', '[['] as const;
const prop = (o: unknown, key: string): unknown => (o !== null && typeof o === 'object' ? (o as Record<string, unknown>)[key] : undefined);

/**
 * Each What's new file passes `validateWhatsNew` (Task 1), which holds the file-name rule (preflight row 5). And no item's title or text,
 * in either language, holds `**` or `[[`: What's new shows plain text, so those marks would show as typed (Task 16 ruling R2).
 */
export function checkWhatsNew(files: { name: string; json: unknown }[]): string[] {
  const out: string[] = [];
  for (const f of files) {
    out.push(...validateWhatsNew(f.json, `whats-new/${f.name}`));
    const items = prop(f.json, 'items');
    if (!Array.isArray(items)) continue;
    const v = prop(f.json, 'version');
    const version = typeof v === 'string' ? v : f.name.replace(/\.json$/, '');
    items.forEach((it: unknown, i) => {
      for (const field of ['title', 'text'] as const) {
        for (const lang of ['en', 'ar'] as const) {
          const s = prop(prop(it, field), lang);
          if (typeof s !== 'string') continue;
          const marks = WHATS_NEW_MARKS.filter((m) => s.includes(m)).map((m) => `"${m}"`);
          if (marks.length > 0) {
            out.push(`What's new ${version} item ${i + 1} ${field}: the ${LANG_NAME[lang]} has ${marks.join(' and ')}, which What's new shows as typed; write plain text.`);
          }
        }
      }
    });
  }
  return out;
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// Group 6: the pictures (shots.test.ts, D5)

/**
 * Each step's shot has an entry in both manifests, its file exists (`file(lang, entry.file)`, null when absent) and, when the step has an
 * anchor, a box for it; each picture is at most MAX_PICTURE_KB and all of them together at most PICTURE_BUDGET_MB; each manifest entry is
 * some step's shot. Sizes round up (KB of 1024 bytes, MB of 1024 × 1024 to one decimal), so a picture over the limit never reads as on it.
 */
export function checkShots(guides: GuideFile[], manifests: Record<Lang, Manifest>, file: (lang: Lang, path: string) => { bytes: number } | null): string[] {
  const out: string[] = [];
  const used = new Set<string>();
  for (const g of guides) {
    g.steps.forEach((s, i) => {
      if (s.shot === null || s.shot === undefined) return;
      const key = `${g.id}/${s.shot}`;
      used.add(key);
      for (const lang of ['en', 'ar'] as const) {
        const entry = Object.prototype.hasOwnProperty.call(manifests[lang].shots, key) ? manifests[lang].shots[key] : undefined;
        if (!entry) { out.push(`${g.id} step ${i + 1}: shot ${s.shot} has no picture in ${lang}.`); continue; }
        if (file(lang, entry.file) === null) out.push(`${g.id} step ${i + 1}: picture ${lang}/${entry.file} is missing.`);
        if (s.anchor !== undefined && !Object.prototype.hasOwnProperty.call(entry.boxes, s.anchor)) {
          out.push(`${g.id} step ${i + 1}: picture ${lang}/${entry.file} has no box for anchor ${s.anchor}.`);
        }
      }
    });
  }
  let total = 0;
  for (const lang of ['en', 'ar'] as const) {
    for (const entry of Object.values(manifests[lang].shots)) {
      const f = file(lang, entry.file);
      if (f === null) continue;
      total += f.bytes;
      if (f.bytes > MAX_PICTURE_KB * 1024) out.push(`Picture ${lang}/${entry.file} is ${Math.ceil(f.bytes / 1024)} KB; the limit is ${MAX_PICTURE_KB} KB.`);
    }
  }
  if (total > PICTURE_BUDGET_MB * MB) out.push(`Help pictures total ${(Math.ceil((total / MB) * 10) / 10).toFixed(1)} MB; the budget is ${PICTURE_BUDGET_MB} MB.`);
  for (const lang of ['en', 'ar'] as const) {
    for (const key of Object.keys(manifests[lang].shots)) if (!used.has(key)) out.push(`Manifest ${lang} entry ${key} is used by no guide.`);
  }
  return out;
}
