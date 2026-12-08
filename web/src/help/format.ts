import type { Action, Lang, Role } from './types';

/** The rules of the help content files (spec §1, "Exact values"). Pure: every validator returns one message per problem, each starting with the file's path. */

export const GUIDE_ID_RE = /^[a-z]+(-[a-z0-9]+){1,5}$/;
export const ANCHOR_RE = /^[a-z][a-z0-9]*(\.[a-z0-9-]+){1,4}$/;
const SEMVER_RE = /^\d+\.\d+\.\d+$/;
const SCRIPT_PATTERN = '^scenarios/[a-z0-9-]+\\.mjs$';
const SCRIPT_RE = new RegExp(SCRIPT_PATTERN);
const REGION_RE = new RegExp(`^region:${ANCHOR_RE.source.slice(1)}`);

/** A shot id inside a guide; the manifest keys are `<guideId>/<shotId>`. */
export const SHOT_ID_RE = /^[a-z][a-z0-9-]*$/;

export const LIMITS = {
  steps: 7, titleEn: 60, titleAr: 70, summary: 180, step: 220, keywords: 12, related: 5,
  whatsNewItems: 8, whatsNewTitle: 70, whatsNewText: 240, whatsNewShown: 6,
} as const;

/** The arity of each capture action (arguments after the name). `gone` waits until its anchor has left the screen (a dialog closed, a row went). */
export const ACTIONS: Record<Action[0], number> = {
  goto: 1, click: 1, fill: 2, select: 2, check: 1, press: 1, wait: 1, gone: 1, scroll: 1, offline: 1, sign: 1, scan: 1, tab: 1, open: 1, back: 0,
};
/** Actions whose first argument is an anchor. */
export const ANCHOR_ACTIONS: ReadonlySet<string> = new Set(['click', 'fill', 'select', 'check', 'wait', 'gone', 'scroll', 'sign', 'open']);
/** Actions that can change data, so the guide must use fixtures of its own (D21). */
export const MUTATING: readonly Action[0][] = ['click', 'fill', 'select', 'check', 'sign', 'scan', 'press'];

export const ROLES: readonly Role[] = ['technician', 'engineer', 'storekeeper', 'admin', 'requester'];
export const PATH_ROLES = ['technician', 'engineer', 'storekeeper', 'admin'] as const;
export const KINDS = ['start', 'learn', 'task'] as const;
export const DEVICES = ['phone', 'desktop'] as const;
export const NOTES = ['info', 'tip', 'warning'] as const;
export const CAPTURE_USERS = ['admin', 'engineer', 'technician', 'storekeeper', 'requester', 'none'] as const;

/** The fields a guide file must have. `guide.schema.json` lists the same ones in `required`; a test keeps the two equal. */
export const GUIDE_REQUIRED = [
  'schema', 'id', 'kind', 'device', 'module', 'roles', 'since', 'routes', 'permissions', 'title', 'summary', 'keywords', 'steps', 'related', 'capture',
] as const;

type Obj = Record<string, unknown>;
const isObj = (v: unknown): v is Obj => typeof v === 'object' && v !== null && !Array.isArray(v);
const isText = (v: unknown): v is string => typeof v === 'string' && v.trim() !== '';
const len = (s: string) => [...s].length;
const oneOf = (list: readonly string[]) => list.join(', ');

/** True when a text has a `[[` or `]]` that is not part of a well-formed `[[key]]`. */
const labelFormProblem = (text: string): boolean => {
  const bare = text.replace(/\[\[[a-zA-Z0-9_.-]+\]\]/g, '');
  return bare.includes('[[') || bare.includes(']]');
};

/** Problems of any guide text: no line breaks, HTML, links or images. */
const plainProblems = (text: string): string[] => {
  const out: string[] = [];
  if (/[\r\n]/.test(text)) out.push('has a line break');
  if (/[<>]/.test(text)) out.push('contains < or >');
  if (text.includes('](')) out.push('contains ](');
  if (/http/i.test(text)) out.push('contains http');
  return out;
};

/** Problems with the marks in a text: only `[[key]]` and paired `**` are allowed, besides the plain rules. */
const markupProblems = (text: string): string[] => {
  const out = plainProblems(text);
  if (labelFormProblem(text)) out.push('has a [[label]] that is not [[key]]');
  else if ((text.replace(/\[\[[a-zA-Z0-9_.-]+\]\]/g, '').match(/\*\*/g) ?? []).length % 2 === 1) out.push('has an unpaired **');
  return out;
};

/** Problems of a keyword (carry-over 4): plain words, as search reads them typed (search.ts), so no `[[label]]` and no `**` either. */
const keywordProblems = (text: string): string[] => {
  const out = plainProblems(text);
  if (/\*\*|\[\[|\]\]/.test(text)) out.push('has [[ ]] or ** marks; keywords are plain words');
  return out;
};

type Ctx = { path: string; errs: string[]; add: (field: string, problem: string) => void };
const ctx = (path: string): Ctx => {
  const errs: string[] = [];
  return { path, errs, add: (field, problem) => errs.push(field ? `${path}: ${field} ${problem}` : `${path}: ${problem}`) };
};

/** `{ en, ar }` with both sides non-empty text, within the limits and the markup rules. A missing value is the caller's business (`undefined` is skipped). */
const checkBi = (c: Ctx, field: string, v: unknown, limits: { en?: number; ar?: number } = {}) => {
  if (v === undefined) return;
  if (!isObj(v)) { c.add(field, 'is not { en, ar }'); return; }
  for (const lang of ['en', 'ar'] as const) {
    const s = v[lang];
    if (!isText(s)) { c.add(`${field}.${lang}`, 'is empty'); continue; }
    const limit = limits[lang];
    if (limit !== undefined && len(s) > limit) c.add(`${field}.${lang}`, `is ${len(s)} characters; the limit is ${limit}`);
    for (const p of markupProblems(s)) c.add(`${field}.${lang}`, p);
  }
};

const checkList = (c: Ctx, field: string, v: unknown, max: number, pattern: RegExp, what: string) => {
  if (!Array.isArray(v)) { c.add(field, `is not an array of ${what}`); return; }
  if (v.length > max) c.add(field, `has ${v.length} entries; the limit is ${max}`);
  v.forEach((x, i) => { if (typeof x !== 'string' || !pattern.test(x)) c.add(`${field}[${i}]`, `'${String(x)}' does not match ${pattern}`); });
};

const checkRoles = (c: Ctx, field: string, v: unknown) => {
  if (!Array.isArray(v) || v.length === 0) { c.add(field, 'is empty'); return; }
  v.forEach((r, i) => { if (!(ROLES as readonly unknown[]).includes(r)) c.add(`${field}[${i}]`, `'${String(r)}' is not a role`); });
};

/** `2026-02-31` is not a date: it must survive a round trip. */
const isRealDate = (s: string): boolean => { const d = new Date(`${s}T00:00:00Z`); return !Number.isNaN(d.getTime()) && d.toISOString().slice(0, 10) === s; };

const fileStem = (path: string) => (path.split(/[\\/]/).pop() ?? '').replace(/\.json$/, '');

/** The text of a fill or select (E41): a string, or `{ en, ar }`, either with `[[key]]` labels and `{name}` fixture values. */
const checkActionText = (c: Ctx, field: string, v: unknown) => {
  if (typeof v === 'string') {
    if (v.trim() === '') c.add(field, 'text is empty');
    else if (labelFormProblem(v)) c.add(field, 'text has a [[label]] that is not [[key]]');
    return;
  }
  if (isObj(v) && Object.keys(v).sort().join() === 'ar,en') {
    for (const lang of ['en', 'ar'] as const) {
      const s = v[lang];
      if (!isText(s)) c.add(field, `text.${lang} is empty`);
      else if (labelFormProblem(s)) c.add(field, `text.${lang} has a [[label]] that is not [[key]]`);
    }
    return;
  }
  c.add(field, 'text is not a string or { en, ar }');
};

const checkAction = (c: Ctx, field: string, a: unknown) => {
  if (!Array.isArray(a) || typeof a[0] !== 'string') { c.add(field, "is not an action list like ['click', 'anchor']"); return; }
  const name = a[0];
  if (!Object.prototype.hasOwnProperty.call(ACTIONS, name)) { c.add(field, `'${name}' is not an action`); return; }
  const want = ACTIONS[name as Action[0]];
  const got = a.length - 1;
  if (got !== want) { c.add(field, `'${name}' takes ${want} ${want === 1 ? 'argument' : 'arguments'}, not ${got}`); return; }
  if (name === 'offline') { if (typeof a[1] !== 'boolean') c.add(field, "'offline' needs true or false"); return; }
  if (name === 'back') return;
  if (!isText(a[1])) { c.add(field, `'${name}' needs a text argument`); return; }
  if (ANCHOR_ACTIONS.has(name) && !ANCHOR_RE.test(a[1])) c.add(field, `anchor '${a[1]}' does not match ${ANCHOR_RE}`);
  if (name === 'fill' || name === 'select') checkActionText(c, field, a[2]);
};

const checkCapture = (c: Ctx, cap: unknown): Set<string> | null => {
  if (!isObj(cap)) { c.add('capture', 'is not an object'); return null; }
  if (!(CAPTURE_USERS as readonly unknown[]).includes(cap.user)) c.add('capture.user', `'${String(cap.user)}' is not one of ${oneOf(CAPTURE_USERS)}`);
  if (!isText(cap.start)) c.add('capture.start', 'is empty');
  if (cap.fixtures !== undefined) {
    if (!isObj(cap.fixtures)) c.add('capture.fixtures', 'is not an object');
    else for (const [k, v] of Object.entries(cap.fixtures)) if (!isText(v)) c.add(`capture.fixtures.${k}`, 'is not a fixture name');
  }
  if (cap.script !== undefined && !(typeof cap.script === 'string' && SCRIPT_RE.test(cap.script))) c.add('capture.script', `'${String(cap.script)}' does not match ${SCRIPT_PATTERN}`);
  if (!Array.isArray(cap.shots)) { c.add('capture.shots', 'is not an array'); return null; }
  const ids = new Set<string>();
  cap.shots.forEach((shot: unknown, i) => {
    const f = `capture.shots[${i}]`;
    if (!isObj(shot)) { c.add(f, 'is not an object'); return; }
    if (!isText(shot.id)) c.add(`${f}.id`, 'is empty');
    else {
      if (!SHOT_ID_RE.test(shot.id)) c.add(`${f}.id`, `'${shot.id}' does not match ${SHOT_ID_RE}`);
      else if (ids.has(shot.id)) c.add(`${f}.id`, `'${shot.id}' is used twice`);
      ids.add(shot.id);
    }
    if (shot.crop !== undefined && !(typeof shot.crop === 'string' && (['main', 'page', 'drawer', 'modal'].includes(shot.crop) || REGION_RE.test(shot.crop)))) {
      c.add(`${f}.crop`, `'${String(shot.crop)}' is not main, page, drawer, modal or region:<anchor>`);
    }
    if (!Array.isArray(shot.do)) { c.add(`${f}.do`, 'is not an array'); return; }
    shot.do.forEach((a: unknown, j) => checkAction(c, `${f}.do[${j}]`, a));
  });
  return ids;
};

const checkStep = (c: Ctx, i: number, step: unknown, shotIds: Set<string> | null) => {
  const f = `steps[${i}]`;
  if (!isObj(step)) { c.add(f, 'is not an object'); return; }
  if (step.text === undefined) c.add(`${f}.text`, 'is missing');
  checkBi(c, `${f}.text`, step.text, { en: LIMITS.step, ar: LIMITS.step });
  if (step.shot === undefined) c.add(`${f}.shot`, 'is missing; use a shot id, or null with a noShot reason');
  else if (step.shot === null) {
    if (step.noShot === undefined) c.add(`${f}.noShot`, 'is missing; a step with shot null needs a reason');
    else if (typeof step.noShot !== 'string' || len(step.noShot) < 15) c.add(`${f}.noShot`, `'${String(step.noShot)}' is shorter than 15 characters`);
    else if (!step.noShot.includes(' ')) c.add(`${f}.noShot`, 'has no space; write a sentence');
  } else if (typeof step.shot !== 'string') c.add(`${f}.shot`, 'is not a shot id or null');
  else if (shotIds && !shotIds.has(step.shot)) c.add(`${f}.shot`, `'${step.shot}' is not a shot of capture.shots`);
  if (step.anchor !== undefined && !(typeof step.anchor === 'string' && ANCHOR_RE.test(step.anchor))) c.add(`${f}.anchor`, `'${String(step.anchor)}' does not match ${ANCHOR_RE}`);
  if (step.note !== undefined && !(NOTES as readonly unknown[]).includes(step.note)) c.add(`${f}.note`, `'${String(step.note)}' is not one of ${oneOf(NOTES)}`);
};

/** One guide file. `path` is the file's path (its name must be `<id>.json`). */
export const validateGuide = (json: unknown, path: string): string[] => {
  const c = ctx(path);
  if (!isObj(json)) { c.add('', 'is not an object'); return c.errs; }
  const g = json;
  for (const f of GUIDE_REQUIRED) if (g[f] === undefined) c.add(f, 'is missing');

  if (g.schema !== undefined && g.schema !== 1) c.add('schema', `'${String(g.schema)}' is not 1`);
  if (g.id !== undefined) {
    if (typeof g.id !== 'string') c.add('id', 'is not text');
    else {
      if (!GUIDE_ID_RE.test(g.id)) c.add('id', `'${g.id}' does not match ${GUIDE_ID_RE}`);
      if (g.id.length > 40) c.add('id', `is ${g.id.length} characters; the limit is 40`);
      if (g.id !== fileStem(path)) c.add('id', `'${g.id}' is not the file name '${fileStem(path)}'`);
    }
  }
  if (g.kind !== undefined && !(KINDS as readonly unknown[]).includes(g.kind)) c.add('kind', `'${String(g.kind)}' is not one of ${oneOf(KINDS)}`);
  if (g.device !== undefined && !(DEVICES as readonly unknown[]).includes(g.device)) c.add('device', `'${String(g.device)}' is not one of ${oneOf(DEVICES)}`);
  if (g.module !== undefined && !isText(g.module)) c.add('module', 'is empty');
  if (g.roles !== undefined) checkRoles(c, 'roles', g.roles);
  if (g.since !== undefined && !(typeof g.since === 'string' && SEMVER_RE.test(g.since))) c.add('since', `'${String(g.since)}' is not a version like 0.43.0`);

  const capUser = isObj(g.capture) ? g.capture.user : undefined;
  if (g.routes !== undefined) {
    if (!Array.isArray(g.routes)) c.add('routes', 'is not an array');
    else {
      if (g.routes.length === 0 && capUser !== 'none') c.add('routes', 'is empty; only a guide captured as user none may have no routes');
      g.routes.forEach((r: unknown, i) => { if (typeof r !== 'string' || !r.startsWith('/')) c.add(`routes[${i}]`, `'${String(r)}' does not start with /`); });
    }
  }
  if (g.permissions !== undefined && !(Array.isArray(g.permissions) && g.permissions.every(isText))) c.add('permissions', 'is not an array of permission codes');
  if (g.offline !== undefined) {
    if (typeof g.offline !== 'boolean') c.add('offline', 'is not true or false');
    else if (g.device === 'desktop') c.add('offline', 'is only for phone guides');
  }
  if (g.doItNow !== undefined && !(typeof g.doItNow === 'string' && g.doItNow.startsWith('/'))) c.add('doItNow', `'${String(g.doItNow)}' does not start with /`);

  checkBi(c, 'title', g.title, { en: LIMITS.titleEn, ar: LIMITS.titleAr });
  checkBi(c, 'summary', g.summary, { en: LIMITS.summary, ar: LIMITS.summary });
  if (g.keywords !== undefined) {
    if (!isObj(g.keywords)) c.add('keywords', 'is not { en, ar }');
    else {
      for (const lang of ['en', 'ar'] as const) {
        const list = g.keywords[lang];
        if (!Array.isArray(list) || list.length === 0) { c.add(`keywords.${lang}`, 'is empty'); continue; }
        if (list.length > LIMITS.keywords) c.add(`keywords.${lang}`, `has ${list.length} entries; the limit is ${LIMITS.keywords}`);
        list.forEach((k: unknown, i) => {
          if (!isText(k)) c.add(`keywords.${lang}[${i}]`, 'is empty');
          else for (const p of keywordProblems(k)) c.add(`keywords.${lang}[${i}]`, p);
        });
      }
    }
  }

  const shotIds = g.capture !== undefined ? checkCapture(c, g.capture) : null;
  if (g.steps !== undefined) {
    if (!Array.isArray(g.steps)) c.add('steps', 'is not an array');
    else if (g.steps.length === 0) c.add('steps', 'is empty');
    else {
      if (g.steps.length > LIMITS.steps) c.add('steps', `has ${g.steps.length} entries; the limit is ${LIMITS.steps}`);
      g.steps.forEach((s: unknown, i) => checkStep(c, i, s, shotIds));
    }
  }
  if (g.related !== undefined) checkList(c, 'related', g.related, LIMITS.related, GUIDE_ID_RE, 'guide ids');
  return c.errs;
};

/** One What's new file; `fileName` must be `<version>.json` with the file's own `version`. */
export const validateWhatsNew = (json: unknown, fileName: string): string[] => {
  const c = ctx(fileName);
  if (!isObj(json)) { c.add('', 'is not an object'); return c.errs; }
  const m = /^(\d+\.\d+\.\d+)\.json$/.exec(fileName.split(/[\\/]/).pop() ?? '');
  if (!m) c.add('file name', 'is not <version>.json with a version like 0.43.0');
  else if (json.version !== m[1]) c.add('version', `'${String(json.version)}' is not the file name's version ${m[1]}`);
  if (typeof json.date !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(json.date) || !isRealDate(json.date)) c.add('date', `'${String(json.date)}' is not YYYY-MM-DD`);
  if (!Array.isArray(json.items) || json.items.length === 0) c.add('items', 'is empty');
  else {
    if (json.items.length > LIMITS.whatsNewItems) c.add('items', `has ${json.items.length} entries; the limit is ${LIMITS.whatsNewItems}`);
    json.items.forEach((it: unknown, i) => {
      const f = `items[${i}]`;
      if (!isObj(it)) { c.add(f, 'is not an object'); return; }
      checkRoles(c, `${f}.roles`, it.roles);
      if (it.title === undefined) c.add(`${f}.title`, 'is missing');
      checkBi(c, `${f}.title`, it.title, { en: LIMITS.whatsNewTitle, ar: LIMITS.whatsNewTitle });
      if (it.text === undefined) c.add(`${f}.text`, 'is missing');
      checkBi(c, `${f}.text`, it.text, { en: LIMITS.whatsNewText, ar: LIMITS.whatsNewText });
      if (it.guide !== undefined && !(typeof it.guide === 'string' && GUIDE_ID_RE.test(it.guide))) c.add(`${f}.guide`, `'${String(it.guide)}' does not match ${GUIDE_ID_RE}`);
    });
  }
  return c.errs;
};

/** `modules.json`: unique keys, both languages, an icon (a Tabler icon name) and, optionally, `anyOf` permission codes. */
export const validateModules = (json: unknown): string[] => {
  const c = ctx('modules.json');
  if (!Array.isArray(json)) { c.add('', 'is not an array'); return c.errs; }
  const keys = new Set<string>();
  json.forEach((m: unknown, i) => {
    const f = `modules[${i}]`;
    if (!isObj(m)) { c.add(f, 'is not an object'); return; }
    if (!isText(m.key)) c.add(`${f}.key`, 'is empty');
    else if (keys.has(m.key)) c.add(`${f}.key`, `'${m.key}' is used twice`);
    else keys.add(m.key);
    if (!isText(m.icon)) c.add(`${f}.icon`, 'is empty');
    if (m.title === undefined) c.add(`${f}.title`, 'is missing');
    checkBi(c, `${f}.title`, m.title);
    if (m.text === undefined) c.add(`${f}.text`, 'is missing');
    checkBi(c, `${f}.text`, m.text);
    if (m.anyOf !== undefined && !(Array.isArray(m.anyOf) && m.anyOf.every(isText))) c.add(`${f}.anyOf`, 'is not an array of permission codes');
  });
  return c.errs;
};

/** `paths.json`: exactly the four path roles, each an array of guide ids. */
export const validatePaths = (json: unknown): string[] => {
  const c = ctx('paths.json');
  if (!isObj(json)) { c.add('', 'is not an object'); return c.errs; }
  for (const k of Object.keys(json)) if (!(PATH_ROLES as readonly string[]).includes(k)) c.add('', `key '${k}' is not a path; the keys are ${oneOf(PATH_ROLES)}`);
  for (const role of PATH_ROLES) {
    if (json[role] === undefined) c.add(role, 'is missing');
    else checkList(c, role, json[role], Infinity, GUIDE_ID_RE, 'guide ids');
  }
  return c.errs;
};

/**
 * `allowlist.json`: an array of `{ screen, reason }`, each screen a path listed once. The reason rule (15+ characters with a space) is the
 * guard's, with the screen rules it belongs to (guard.ts `checkScreens`).
 */
export const validateAllowlist = (json: unknown): string[] => {
  const c = ctx('allowlist.json');
  if (!Array.isArray(json)) { c.add('', 'is not an array'); return c.errs; }
  const seen = new Set<string>();
  json.forEach((e: unknown, i) => {
    const f = `[${i}]`;
    if (!isObj(e)) { c.add(f, 'is not an object'); return; }
    if (!isText(e.screen)) c.add(`${f}.screen`, 'is empty');
    else {
      if (!e.screen.startsWith('/')) c.add(`${f}.screen`, `'${e.screen}' does not start with /`);
      if (seen.has(e.screen)) c.add(`${f}.screen`, `'${e.screen}' is listed twice`);
      seen.add(e.screen);
    }
  });
  return c.errs;
};

const SHOT_KEY_RE = new RegExp(`^${GUIDE_ID_RE.source.slice(1, -1)}/${SHOT_ID_RE.source.slice(1)}`);
const positive = (v: unknown) => typeof v === 'number' && Number.isFinite(v) && v > 0;

/** `shots/<lang>.json` (D23). A `0.0.0` manifest with no shots is valid; `release.sh` is what refuses it. */
export const validateManifest = (json: unknown, lang: Lang): string[] => {
  const c = ctx(`shots/${lang}.json`);
  if (!isObj(json)) { c.add('', 'is not an object'); return c.errs; }
  if (typeof json.version !== 'string' || !SEMVER_RE.test(json.version)) c.add('version', `'${String(json.version)}' is not a version like 0.43.0`);
  if (typeof json.frozenAt !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/.test(json.frozenAt)) c.add('frozenAt', `'${String(json.frozenAt)}' is not like 2026-05-12T07:00:00Z`);
  if (!isObj(json.shots)) { c.add('shots', 'is missing'); return c.errs; }
  for (const [key, e] of Object.entries(json.shots)) {
    if (!SHOT_KEY_RE.test(key)) { c.add('', `shots key '${key}' is not <guideId>/<shotId>`); continue; }
    const f = `shots['${key}']`;
    if (!isObj(e)) { c.add(f, 'is not an object'); continue; }
    if (typeof e.file !== 'string' || !new RegExp(`^(phone|desktop)/${key}\\.webp$`).test(e.file)) c.add(`${f}.file`, `'${String(e.file)}' is not <device>/${key}.webp`);
    if (!positive(e.w)) c.add(`${f}.w`, 'is not a positive number');
    if (!positive(e.h)) c.add(`${f}.h`, 'is not a positive number');
    if (!positive(e.scale)) c.add(`${f}.scale`, 'is not a positive number');
    if (typeof e.raw !== 'string' || !/^[0-9a-f]{64}$/.test(e.raw)) c.add(`${f}.raw`, 'is not a sha256');
    if (!isObj(e.boxes)) { c.add(`${f}.boxes`, 'is missing'); continue; }
    for (const [anchor, box] of Object.entries(e.boxes)) {
      if (!ANCHOR_RE.test(anchor)) c.add(`${f}.boxes`, `anchor '${anchor}' does not match ${ANCHOR_RE}`);
      if (!(Array.isArray(box) && box.length === 4 && box.every((n) => typeof n === 'number' && Number.isFinite(n) && n >= 0))) c.add(`${f}.boxes['${anchor}']`, 'is not [x, y, w, h]');
    }
  }
  return c.errs;
};
