/**
 * The help capture run (0.43.0, spec §10 "The run", plan Task 8), inside the `capture` container of scripts/help-shots/compose.yml:
 * `node /opt/capture/src/capture.mjs X.Y.Z [--only id[,id…]]`. scripts/help-shots.sh starts it; nothing else should.
 *
 * It signs up the four capture organizations, makes their users and fixtures, opens every guide in Chromium, takes its pictures and
 * writes web/src/help/shots/<lang>/ and <lang>.json (mounted at /help). The pure logic is lib.mjs (tested by lib.test.mjs); this file is
 * the input and output around it.
 *
 * Output: every secret of the run is listed in SECRETS, and everything printed goes through say() or fail(), which pass it through
 * lib.redact first.
 * Exit codes: 0 done, 1 failed (the guide, shot or step and anchor are named), 2 wrong arguments, 3 too many pictures changed.
 * HELP_SHOTS_KEEP_GOING=1 (0.44.0): a guide that fails is noted and the run goes on with the next guide and organization; at the end every
 * failure is listed and the run fails (exit 1) with nothing written. Setup and fixture errors still stop it at once.
 */
import { chromium, request } from '@playwright/test';
import pixelmatch from 'pixelmatch';
import pngjs from 'pngjs';
import QRCode from 'qrcode';
import sharp from 'sharp';
import { createHash, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import * as lib from './lib.mjs';

const { PNG } = pngjs;
const SRC = dirname(fileURLToPath(import.meta.url));
const HELP = '/help';
const LOCALE_DIR = '/locales';
const APP = lib.APP_ORIGIN;
const MAILPIT = process.env.MAILPIT_URL || 'http://mailpit:8025';
const MAP_HOSTS = (process.env.MAP_HOSTS || '').split(/\s+/).filter(Boolean);
const ALLOW_CHURN = process.env.HELP_SHOTS_ALLOW_CHURN === '1';
// A shakedown run lists every faulty guide in one go instead of stopping at the first (one restart per fault otherwise).
const KEEP_GOING = process.env.HELP_SHOTS_KEEP_GOING === '1';
const LANGS = ['en', 'ar'];
const MB = 1024 * 1024;

/** The run's secrets (the users' passwords); the two printers below blank them out of everything they print. */
const SECRETS = [];
/** Keep-going mode: every guide that failed, `{ org, guide, message }`; fail() lists them first, whatever ends the run. */
const FAILURES = [];
function say(text) {
  console.log(lib.redact(text, SECRETS));
}
function fail(text, code) {
  if (FAILURES.length > 0) say(lib.keepGoingReport(FAILURES));
  console.error(lib.redact(text, SECRETS));
  process.exit(code);
}

/** A failure the run reports as it is (a guide, step and anchor named), with its exit code. */
class RunError extends Error {
  constructor(message, code = 1) {
    super(message);
    this.code = code;
  }
}

/** The message and exit code of anything that ends the run; a stack only for what is not a RunError. */
const failure = (e) => [e instanceof RunError ? e.message : String(e?.stack ?? e), e instanceof RunError ? e.code : 1];
// Node's own report of an unhandled failure prints the stack unredacted; these route it through fail() instead.
process.on('unhandledRejection', (e) => fail(...failure(e)));
process.on('uncaughtException', (e) => fail(...failure(e)));

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const sha256 = (data) => createHash('sha256').update(data).digest('hex');
const readJson = (path) => JSON.parse(readFileSync(path, 'utf8'));

// ---- fixed settings (Exact values "Pictures", D40)

/** Fixed user agents, so a "signed-in devices" list reads the same whatever Chromium the image carries. */
const UA = {
  phone: 'Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 Mobile Safari/537.36',
  desktop: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 Safari/537.36',
  api: 'CMX help capture',
};
/** The CAI demo site (SampleData.cs:19), where the phone stands. */
const CAI = { latitude: 30.0444, longitude: 31.2357 };
const DEVICES = {
  phone: { viewport: { width: 360, height: 780 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true, userAgent: UA.phone, geolocation: CAI, permissions: ['geolocation'] },
  desktop: { viewport: { width: 1280, height: 800 }, deviceScaleFactor: 1, userAgent: UA.desktop },
};
const LOCALE = { en: 'en-US', ar: 'ar-EG' };
/** Camera prompts answered, a fake camera, and WebGL in software for the maps (B11). */
const CHROMIUM_ARGS = ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream', '--enable-unsafe-swiftshader'];
const WAIT = { anchor: 15_000, quiet: 500, loading: 30_000, outbox: 60_000, camera: 30_000, health: 300_000, mail: 60_000 };
/** The lazy parts of the phone app that a guide may open after offline(true): the map, the help pages, and the help texts. */
const WARM = /^assets\/(TechMap|TechHelpPages|maplibre|en|ar)-[a-z0-9]+\.(js|css)$/;

// ---- the inputs

function walk(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? walk(join(dir, e.name)) : [join(dir, e.name)]));
}

function loadGuides() {
  const guides = new Map();
  for (const file of walk(join(HELP, 'guides')).filter((f) => f.endsWith('.json')).sort()) {
    const g = readJson(file);
    const name = file.split('/').pop().slice(0, -'.json'.length);
    if (g.id !== name) throw new RunError(`${relative(HELP, file)}: the id ${g.id} is not the file name.`);
    if (!g.capture || !Array.isArray(g.capture.shots)) throw new RunError(`${g.id} has no capture.`);
    guides.set(g.id, g);
  }
  return guides;
}

/** fixtures.json without its "//" notes; the canned AI answers (D17: one file per endpoint, `{ route, body }`); the locales (E41). */
let FIXTURES = {};
let AI = [];
let LOCALES = {};
function loadInputs() {
  FIXTURES = Object.fromEntries(Object.entries(readJson(join(SRC, 'fixtures.json'))).filter(([k]) => !k.startsWith('//')));
  AI = walk(join(SRC, 'ai')).filter((f) => f.endsWith('.json')).sort().map((file) => ({ file: relative(SRC, file), ...readJson(file) }));
  for (const a of AI) if (typeof a.route !== 'string' || a.body === undefined) throw new RunError(`${a.file} needs "route" and "body".`);
  LOCALES = Object.fromEntries(LANGS.map((lang) => [lang, readJson(join(LOCALE_DIR, `${lang}.json`))]));
}
const manifestPath = (lang) => join(HELP, 'shots', `${lang}.json`);

/**
 * Checks that need no stack: fixture names, a guide that changes data using only its own fixtures, D21's claims by name, one code per
 * scanning guide, scripts that exist.
 */
function checkGuides(guides) {
  for (const g of guides.values()) {
    for (const f of Object.values(g.capture.fixtures ?? {})) {
      if (!Object.prototype.hasOwnProperty.call(FIXTURES, f)) throw new RunError(`${g.id} names fixture ${f}, which fixtures.json does not have.`);
    }
    if (new Set(scanArgs(g)).size > 1) throw new RunError(`${g.id} scans more than one code; the camera of a guide shows one code.`);
    if (g.capture.script && !existsSync(join(SRC, g.capture.script))) throw new RunError(`${g.id}: ${g.capture.script} is missing.`);
  }
  const claims = [...guides.values()].map((g) => ({ guide: g.id, fixtures: Object.values(g.capture.fixtures ?? {}), mutating: lib.guideMutates(g) }));
  const problems = [...lib.ownFixtureProblems(claims), ...lib.claimCheck(claims)];
  if (problems.length > 0) throw new RunError(problems.join('\n'));
}

const scanArgs = (g) => g.capture.shots.flatMap((s) => s.do.filter((a) => a[0] === 'scan').map((a) => a[1]));

// ---- the app and its API

async function waitForHealth() {
  const until = Date.now() + WAIT.health;
  for (;;) {
    try {
      const res = await fetch(`${APP}/api/health`);
      if (res.ok) return;
    } catch {
      // still starting
    }
    if (Date.now() > until) throw new RunError('The app did not answer /api/health within 5 minutes.');
    await sleep(2000);
  }
}

/** The server's clock, from its Date header; the browser starts its clock there (Exact values "Clock"). */
async function serverTime() {
  const res = await fetch(`${APP}/api/health`);
  const t = Date.parse(res.headers.get('date') ?? '');
  if (!Number.isFinite(t)) throw new RunError('The app sent no Date header.');
  const start = Date.parse(lib.FROZEN_AT);
  if (t < start || t > start + 12 * 3600_000) throw new RunError(`The app's clock is not frozen (datefudge): it says ${new Date(t).toISOString()}.`);
  return t;
}

/** One signed-in API session (cookies kept by Playwright's request context). */
class Api {
  static async open(lang) {
    const ctx = await request.newContext({ baseURL: APP, userAgent: UA.api, extraHTTPHeaders: { Accept: 'application/json', 'Accept-Language': lang } });
    return new Api(ctx);
  }

  constructor(ctx) {
    this.ctx = ctx;
  }

  get(path) {
    return this.call('GET', path);
  }

  post(path, body, timeout) {
    return this.call('POST', path, body, timeout);
  }

  put(path, body) {
    return this.call('PUT', path, body);
  }

  /** `multipart` (a fixture's `then` form, lib.multipartOf) is sent instead of the JSON body. */
  async call(method, path, body, timeout = 60_000, multipart = undefined) {
    const res = await this.ctx.fetch(path, { method, ...(multipart ? { multipart } : { data: body }), timeout, failOnStatusCode: false });
    const text = await res.text();
    if (!res.ok()) throw new RunError(`${method} ${path} answered ${res.status()}: ${text.slice(0, 400)}`);
    if (!text) return null;
    try {
      return JSON.parse(text);
    } catch {
      return text;
    }
  }

  dispose() {
    return this.ctx.dispose();
  }
}

/**
 * The sign-up link's token from Mailpit; D15: only the link's path and query count (its host is the public address). Only a message
 * addressed to exactly `email` is read (0.43.0): the search's looser matches, such as another organization's e-mail, are skipped.
 */
async function confirmationToken(email) {
  const until = Date.now() + WAIT.mail;
  while (Date.now() < until) {
    const res = await fetch(`${MAILPIT}/api/v1/search?query=${encodeURIComponent(`to:"${email}"`)}`);
    if (res.ok) {
      for (const m of ((await res.json()).messages ?? []).filter((s) => lib.addressedTo(s, email))) {
        const full = await (await fetch(`${MAILPIT}/api/v1/message/${m.ID}`)).json();
        const link = `${full.Text ?? ''} ${full.HTML ?? ''}`.match(/https?:\/\/[^\s"'<>]+\/confirm-email\?[^\s"'<>]+/);
        if (!link) continue;
        const u = new URL(link[0].replace(/&amp;/g, '&'));
        const token = new URLSearchParams(u.search).get('token');
        if (token) return token;
      }
    }
    await sleep(1000);
  }
  throw new RunError(`The sign-up e-mail for ${email} did not arrive.`);
}

/** The EmployeeInput fields of an employee as GET /api/employees/{id} gives it (PeopleEndpoints.cs:16, :99). */
const employeeInput = (e) => ({
  code: e.code, fullName: e.fullName, jobTitle: e.jobTitle, email: e.email, phone: e.phone, tradeIds: e.tradeIds, siteIds: e.siteIds,
  hourlyRate: e.hourlyRate, overtimeRate: e.overtimeRate, isContractor: e.isContractor, company: e.company, userId: e.userId,
  notes: e.notes, isActive: e.isActive, rowVersion: e.rowVersion, workingHours: e.workingHours, companyId: e.companyId,
});

/**
 * One capture organization (Exact values "Capture organizations"): "Demo Suit" signed up and confirmed, the sample data, Africa/Cairo and
 * the language, AI, maps and cycle counting on (F17; cycle counting for Help 2's stock guides, lib.organizationSettings), the five users
 * with random passwords, the Store keeper role, the people linked to their users (B12), and the administrator's two-step reminder marked
 * seen (B15). Returns the users, each with an open API session.
 */
async function setUpOrganization(org, lang) {
  const users = {};
  for (const role of Object.keys(lib.USERS)) {
    const pw = `${randomBytes(18).toString('base64url')}Aa1!`;
    SECRETS.push(pw);
    users[role] = { role, name: lib.USERS[role].name, email: lib.emailFor(role, org), pw };
  }
  const admin = users.admin;
  admin.api = await Api.open(lang);
  const signUp = await admin.api.post('/api/auth/register', { organizationName: 'Demo Suit', fullName: admin.name, email: admin.email, password: admin.pw });
  if (signUp?.confirm) await admin.api.post('/api/auth/confirm-email', { token: await confirmationToken(admin.email) });
  const me = await admin.api.get('/api/auth/me');
  const got = me?.user?.email ?? '';
  if (got.toLowerCase() !== admin.email.toLowerCase()) throw new RunError(`${org}: the sign-up link signed in someone else (${got}), not the new organization's owner.`);
  admin.id = me.user.id;
  await admin.api.put('/api/auth/me/language', { language: lang });

  await admin.api.post('/api/settings/sample-data', undefined, 300_000);
  const current = await admin.api.get('/api/settings');
  await admin.api.put('/api/settings', lib.organizationSettings(current, lang));

  const roles = await admin.api.get('/api/roles');
  const role = (name) => roles.find((r) => r.name === name) ?? (() => { throw new RunError(`${org}: there is no role ${name}.`); })();
  const keeper = await admin.api.post('/api/roles', { name: lib.STORE_KEEPER_ROLE[lang], description: null, permissions: lib.storeKeeperPermissions(role('Technician').permissions) });
  const roleIds = { engineer: role('Maintenance Manager').id, technician: role('Technician').id, storekeeper: keeper.id, requester: role('Requester').id };
  for (const r of ['engineer', 'technician', 'storekeeper', 'requester']) {
    const u = users[r];
    u.id = (await admin.api.post('/api/users', { fullName: u.name, email: u.email, jobTitle: null, phone: null, isActive: true, roleIds: [roleIds[r]], password: u.pw, invite: false })).id;
  }

  const sites = await admin.api.get('/api/sites');
  const people = await admin.api.get('/api/employees');
  for (const r of Object.keys(lib.USERS)) {
    const person = lib.USERS[r].person;
    if (!person) continue;
    const u = users[r];
    if (person.seeded) {
      const found = people.find((p) => p.code === person.code);
      if (!found) throw new RunError(`${org}: the sample data has no person ${person.code}.`);
      await admin.api.put(`/api/employees/${found.id}`, { ...employeeInput(await admin.api.get(`/api/employees/${found.id}`)), userId: u.id });
    } else {
      const site = person.site ? sites.find((s) => s.code === person.site) : null;
      if (person.site && !site) throw new RunError(`${org}: the sample data has no site ${person.site}.`);
      await admin.api.post('/api/employees', {
        code: person.code, fullName: u.name, jobTitle: person.jobTitle, email: u.email, phone: null, siteIds: site ? [site.id] : null,
        isContractor: false, userId: u.id, isActive: true,
      });
    }
  }
  await admin.api.post('/api/auth/me/two-step/nudge-seen');

  for (const r of ['engineer', 'technician', 'storekeeper', 'requester']) {
    const u = users[r];
    u.api = await Api.open(lang);
    await u.api.post('/api/auth/login', { email: u.email, password: u.pw, rememberMe: false, technician: false, endOtherSessions: false });
    await u.api.put('/api/auth/me/language', { language: lang });
  }
  return { org, lang, users };
}

/** fixtures.json for one organization (D21, D48): in fixtures.json's order, what a fixture refers to first. */
async function resolveFixtures(setup, needed) {
  const values = {};
  try {
    for (const name of lib.fixtureOrder(FIXTURES, needed)) {
      const spec = FIXTURES[name];
      const as = spec.as ?? 'admin';
      const api = setup.users[as]?.api;
      if (!api) throw new RunError(`Fixture ${name}: there is no user ${as}.`);
      const fill = (v) => lib.fillValue(v, setup.lang, values, name);
      const then = async (id) => {
        for (const c of lib.thenCalls(spec, setup.lang, values, id, name)) await api.call(c.method, c.path, c.body, undefined, c.form && lib.multipartOf(c.form));
      };
      if (spec.lookup) {
        // A lookup's `then` (Task 15) acts on the record it found, `{id}` being its value: a lock row put on and checked, for example.
        values[name] = lib.lookupValue(await api.get(fill(spec.lookup)), spec, setup.lang, values, name);
        await then(values[name]);
      } else if (spec.create) {
        const made = await api.post(fill(spec.create), fill(spec.body ?? {}));
        if (!made?.id) throw new RunError(`Fixture ${name}: POST ${spec.create} gave no id.`);
        await then(made.id);
        values[name] = lib.fieldValue(made, spec.field, setup.lang, name);
      } else {
        throw new RunError(`Fixture ${name} has neither "lookup" nor "create".`);
      }
    }
  } catch (e) {
    throw e instanceof RunError ? e : new RunError(`${setup.org}: ${e.message}`);
  }
  return values;
}

// ---- the browser

/** D14: the app's own requests go through; the map hosts come from tiles/; the AI from ai/*.json; offline, nothing loads; the rest is refused. */
async function routeContext(run, context, state, lang) {
  await context.route('**/*', (route) => {
    const req = route.request();
    if (state.offline) return route.abort('internetdisconnected');
    const rule = lib.requestRule(req.url(), MAP_HOSTS, req.resourceType());
    if (rule === 'app') return route.continue();
    if (rule === 'tile') return serveTile(run, route);
    let origin = 'unknown';
    try {
      origin = new URL(req.url()).origin;
    } catch {
      // not a URL: refused all the same
    }
    if (origin !== APP) run.refused.set(origin, (run.refused.get(origin) ?? 0) + 1);
    return route.abort('blockedbyclient');
  });
  // Registered after the catch-all, so they answer first.
  for (const answer of AI) {
    const body = JSON.stringify(lib.fillValue(answer.body, lang, {}, answer.file));
    await context.route(answer.route, (route) => (state.offline ? route.abort('internetdisconnected') : route.fulfill({ status: 200, contentType: 'application/json', body })));
  }
}

/** A recorded map file; an unrecorded one is answered empty (the map draws without it) and listed at the end. */
function serveTile(run, route) {
  const url = route.request().url();
  const rel = lib.tilePath(url);
  const file = rel ? join(SRC, 'tiles', rel) : null;
  const headers = { 'Access-Control-Allow-Origin': '*' };
  if (!file || !existsSync(file)) {
    run.missingTiles.add(url);
    return route.fulfill({ status: 204, headers });
  }
  const body = readFileSync(file);
  return route.fulfill({ status: 200, body, contentType: lib.contentTypeFor(rel, body[0]), headers });
}

/** A context of one device and language (D40); its clock starts at the server's unless `clock` is false (the speed probe). */
async function newContext(run, browser, device, lang, state, { clock = true } = {}) {
  const context = await browser.newContext({
    ...DEVICES[device], locale: LOCALE[lang], timezoneId: 'Africa/Cairo', colorScheme: 'light', reducedMotion: 'reduce',
    // The phone's service worker would answer app files itself, out of the routes' sight: blocked, so every request meets the rules.
    serviceWorkers: 'block', acceptDownloads: false,
  });
  try {
    context.setDefaultTimeout(30_000);
    await context.addInitScript({ content: lib.captureInitSource() });
    await context.addInitScript({ content: lib.languageInitSource(lang) });
    await context.addInitScript({ content: lib.cameraTrackerSource() });
    await routeContext(run, context, state, lang);
    if (clock) await context.clock.install({ time: await serverTime() });
    return context;
  } catch (e) {
    // Nobody else holds a context that could not be set up (keep-going mode goes on with the next guide).
    await context.close().catch(() => {});
    throw e;
  }
}

/**
 * Requests in flight on a page, for "network idle": none for 500 ms. Still loading after 30 s fails, naming what is loading. An uncaught
 * error in the page since the last idle fails `label` (the guide, shot and action), for example a lazy part that does not load offline.
 */
function trackNetwork(page) {
  const inflight = new Map();
  const errors = [];
  let last = Date.now();
  page.on('request', (r) => { inflight.set(r, r.url()); last = Date.now(); });
  const done = (r) => { inflight.delete(r); last = Date.now(); };
  page.on('requestfinished', done);
  page.on('requestfailed', done);
  page.on('pageerror', (e) => errors.push(e.message));
  return {
    async idle(label) {
      const until = Date.now() + WAIT.loading;
      for (;;) {
        if (inflight.size === 0 && Date.now() - last >= WAIT.quiet) {
          const failed = lib.pageErrorMessage(label, errors.splice(0));
          if (failed) throw new RunError(failed);
          return;
        }
        if (Date.now() > until) throw new RunError(`${label}: the page was still loading after 30 s (${[...inflight.values()].slice(0, 3).join(', ')}).`);
        await sleep(50);
      }
    },
  };
}

/**
 * A browser session: a context and its page, signed in as `user` unless user is "none". `own` is a browser the session owns (a scanning
 * guide's): closing the session closes it too, even when closing the context fails.
 */
async function openSession(run, browser, setup, device, user, { own = null } = {}) {
  const state = { offline: false };
  let context = null;
  const close = async () => {
    try {
      if (context) await context.close();
    } finally {
      if (own) await own.close();
    }
  };
  try {
    context = await newContext(run, browser, device, setup.lang, state);
    const page = await context.newPage();
    const session = { context, page, state, device, user, label: `${setup.org} ${user} ${device}`, close };
    session.net = trackNetwork(page);
    if (user !== 'none') await signIn(session, setup.users[user]);
    return session;
  } catch (e) {
    // Nobody holds a session that could not be opened (no context, no page, or no sign-in), so what it opened is closed here, its own
    // browser included (keep-going mode goes on with the next guide).
    await close().catch(() => {});
    throw e;
  }
}

/** Through /login (phone: /login?next=%2Ftech%2F, then the first sync), as a person would. */
async function signIn(session, user) {
  const { page, device } = session;
  const label = `Signing in ${user.role} on the ${device}`;
  try {
    await page.goto(`${APP}/login${device === 'phone' ? '?next=%2Ftech%2F' : ''}`);
    await session.net.idle(label);
    await fillField(await actionTarget(page, 'auth.login.email', label), user.email, label);
    await fillField(await actionTarget(page, 'auth.login.password', label), user.pw, label, '{password}');
    const submit = await actionTarget(page, 'auth.login.submit', label);
    if (device === 'phone') {
      // The first sync is waited for together with the click: a click that fails leaves no wait behind to end a keep-going run later as
      // an unhandled rejection.
      await Promise.all([
        page.waitForResponse((r) => new URL(r.url()).pathname === '/api/tech/bundle' && r.status() === 200, { timeout: 60_000 }),
        submit.click(),
      ]);
    } else {
      await submit.click();
      await page.waitForURL((u) => !u.pathname.startsWith('/login'), { timeout: 60_000 });
    }
    await session.net.idle(label);
  } catch (e) {
    throw e instanceof RunError ? e : new RunError(`${label}: ${e.message}`);
  }
}

const anchorSelector = (anchor) => `[data-help="${anchor}"]`;

/**
 * The element an action works on: the one visible element with the anchor, or, when none is visible, the only element with it (a switch
 * or check box whose input Mantine hides). Several visible, or none at all, fails.
 */
async function actionTarget(page, anchor, label) {
  const all = page.locator(anchorSelector(anchor));
  const until = Date.now() + WAIT.anchor;
  for (;;) {
    const visible = all.filter({ visible: true });
    const n = await visible.count();
    if (n === 1) return visible.first();
    if (n > 1) throw new RunError(`${label}: anchor ${anchor} is on the screen ${n} times.`);
    if (Date.now() > until) {
      if ((await all.count()) === 1) return all.first();
      throw new RunError(`${label}: anchor ${anchor} is not on the screen.`);
    }
    await sleep(100);
  }
}

/** The rect (viewport CSS pixels) of the one visible element with the anchor; missing, hidden or several fails with `message`. */
async function visibleRect(page, anchor, message) {
  const visible = page.locator(anchorSelector(anchor)).filter({ visible: true });
  const until = Date.now() + WAIT.anchor;
  for (;;) {
    if (lib.waitOver('wait', await visible.count())) return visible.first().evaluate((el) => { const r = el.getBoundingClientRect(); return { x: r.x, y: r.y, width: r.width, height: r.height }; });
    if (Date.now() > until) throw new RunError(message);
    await sleep(100);
  }
}

/**
 * Picture fix 1 (M3, S13) and carry-over 7: runs in the page on an anchor's element. Its rect, and the fixed and sticky elements around it
 * that could be bars staying on the screen, neither holding the element nor held by it (a tab's own bar is no bar to it), as candidates for
 * lib.stayingBars, which decides. A sticky element's box is its scroll box (a modal's body, say), else the screen, and `inBox` is whether
 * that box holds the anchor (0.44.0: a data table's sticky header covers nothing outside the table); `onTop` is whether the element is on
 * top at its middle (a bar under a dialog's overlay is not). Viewport CSS pixels.
 */
function barsAround(el) {
  const vw = window.innerWidth;
  const vh = window.innerHeight;
  const screen = { top: 0, bottom: vh, width: vw };
  const offset = (v) => { const n = parseFloat(v); return Number.isFinite(n) ? n : null; };
  // The nearest ancestor below the body that clips (a scroll box), or null for the screen.
  const scroller = (b) => {
    for (let s = b.parentElement; s && s !== document.body && s !== document.documentElement; s = s.parentElement) {
      if (/(auto|scroll|overlay|hidden)/.test(getComputedStyle(s).overflowY)) return s;
    }
    return null;
  };
  const boxOf = (s) => { if (!s) return screen; const r = s.getBoundingClientRect(); return { top: r.top, bottom: r.bottom, width: r.width }; };
  // For a failure's message: the tag with its data-help, else with a class that names it (Mantine's own, not its m_ hash), else the first.
  const nameOf = (b) => {
    const tag = b.tagName.toLowerCase();
    const help = b.getAttribute('data-help');
    if (help) return `${tag}[data-help="${help}"]`;
    const classes = [...b.classList];
    const cls = classes.find((c) => !/^m_[0-9a-f]+$/.test(c)) ?? classes[0];
    return cls ? `${tag}.${cls}` : tag;
  };
  const candidates = [];
  for (const b of document.querySelectorAll('body *')) {
    const cs = getComputedStyle(b);
    if ((cs.position !== 'fixed' && cs.position !== 'sticky') || cs.visibility === 'hidden' || b.contains(el) || el.contains(b)) continue;
    const r = b.getBoundingClientRect();
    if (r.width <= 0 || r.height <= 0) continue;
    const hit = document.elementFromPoint(Math.min(Math.max(r.left + r.width / 2, 0), vw - 1), Math.min(Math.max(r.top + r.height / 2, 0), vh - 1));
    const s = cs.position === 'sticky' ? scroller(b) : null;
    candidates.push({
      position: cs.position, top: offset(cs.top), bottom: offset(cs.bottom), y: r.top, height: r.height, width: r.width,
      box: boxOf(s), onTop: !!hit && b.contains(hit), inBox: !s || s.contains(el), name: nameOf(b),
    });
  }
  const r = el.getBoundingClientRect();
  return { rect: { x: r.x, y: r.y, width: r.width, height: r.height }, candidates, vh };
}

/** An anchor's rect and the bars that stay on the screen around it (barsAround in the page, lib.stayingBars here). */
async function around(loc) {
  const { rect, candidates, vh } = await loc.evaluate(barsAround);
  return { rect, bars: lib.stayingBars(candidates, vh), vh };
}

/** Scrolls the element's own scroll box (else the page) down by `dy` CSS pixels; false when it could not move. Runs in the page. */
function scrollBoxBy(el, dy) {
  let s = el.parentElement;
  while (s && !(/(auto|scroll)/.test(getComputedStyle(s).overflowY) && s.scrollHeight > s.clientHeight)) s = s.parentElement;
  const box = s ?? document.scrollingElement;
  const before = box.scrollTop;
  box.scrollBy(0, dy);
  return box.scrollTop !== before;
}

/**
 * Before a `scroll` to an anchor outside any modal dialog: waits up to 2 s for one that is closing to go (picture fix 1), and says what
 * happened (carry-over 7: it said "waited 2000 ms" also when the dialog never went). A bar under a dialog's overlay is no bar (barsAround),
 * so a scroll right after a modal's Save, while its overlay was still fading out, put tech-add-steps' checklist under the header. An open
 * menu or date picker (a Popover, role="dialog" without aria-modal) is not waited for (lib.MODAL_DIALOG).
 */
async function dialogsGone(target, label) {
  const outcome = await lib.until(() => target.evaluate((el, [modal, open]) => {
    if (el.closest(modal)) return true;
    return ![...document.querySelectorAll(open)].some((d) => d.getClientRects().length > 0);
  }, [lib.MODAL_DIALOG, lib.OPEN_DIALOGS]), { tries: 20, every: 100, sleep });
  const line = lib.dialogWaitLine(label, outcome);
  if (line) say(line);
}

/**
 * The `scroll` action: into view, then clear of the bars that stay on the screen (picture fix 1, M3), so the control is not hidden under
 * the phone's header or its Pause / Finish bar, or under a modal's sticky header. A few rounds, as a bar can come or go with the scrolling;
 * at the page's end it stops.
 */
async function scrollClear(target, label) {
  await dialogsGone(target, label);
  await target.scrollIntoViewIfNeeded();
  for (let round = 0; round < 3; round++) {
    const { rect, bars, vh } = await around(target);
    const dy = Math.round(lib.scrollIntoBand(rect, lib.freeBand(bars, vh)));
    if (dy === 0 || !(await target.evaluate(scrollBoxBy, dy))) return;
  }
}

/**
 * A step's box: the one visible element with the anchor, cut to the part not under a bar that stays on the screen (picture fix 1, S13), so
 * a box never runs over the phone's Pause / Finish bar or its tabs. Wholly under one, or off the screen, fails, saying which (0.44.0).
 */
async function stepRect(g, step, anchor) {
  await visibleRect(g.page, anchor, `${g.guide.id} step ${step}: anchor ${anchor} is not on the screen.`);
  const { rect, bars, vh } = await around(g.page.locator(anchorSelector(anchor)).filter({ visible: true }).first());
  const clear = lib.clearOfBars(rect, lib.freeBand(bars, vh));
  if (!clear) throw new RunError(lib.notClearMessage(`${g.guide.id} step ${step}`, anchor, rect, bars, vh));
  return clear;
}

/** Waits until no element with the anchor is visible (the `gone` action: a dialog closed, a row went); still there after 15 s fails with `message`. */
async function goneFrom(page, anchor, message) {
  const visible = page.locator(anchorSelector(anchor)).filter({ visible: true });
  const until = Date.now() + WAIT.anchor;
  for (;;) {
    if (lib.waitOver('gone', await visible.count())) return;
    if (Date.now() > until) throw new RunError(message);
    await sleep(100);
  }
}

/**
 * Fills the anchor's input (or the input inside it) with `value`. `template` is the text before filling: when it names `{password}`, the
 * field must be a password field (lib.passwordFillProblem), so a run's password never shows in a picture.
 */
async function fillField(loc, value, label, template = '') {
  const tag = await loc.evaluate((el) => el.tagName);
  const field = tag === 'INPUT' || tag === 'TEXTAREA' ? loc : loc.locator('input:not([type=hidden]), textarea').first();
  const type = await field.evaluate((el) => (el.tagName === 'INPUT' ? el.type : el.tagName.toLowerCase()));
  const problem = lib.passwordFillProblem(template, type);
  if (problem) throw new RunError(`${label}: ${problem}`);
  await field.fill(value);
}

// ---- a guide

/**
 * E41: `{name}` from the guide's fixtures (and `{email}`, `{password}` and the organization's `{domain}` for fill), then the language, then
 * `[[key]]` labels.
 */
function actionText(g, text, withAccount) {
  const v = withAccount ? { ...g.values, email: g.account.email, password: g.account.pw, domain: lib.domainFor(g.org) } : g.values;
  const filled = typeof text === 'string' ? lib.fillPath(text, v, g.guide.id) : { en: lib.fillPath(text.en, v, g.guide.id), ar: lib.fillPath(text.ar, v, g.guide.id) };
  return lib.resolveText(filled, g.lang, LOCALES[g.lang], g.guide.id);
}

async function go(g, path, label) {
  if (g.session.state.offline) throw new RunError(`${label}: goto while offline; after offline(true) move with in-app links.`);
  await g.page.goto(APP + lib.fillPath(path, g.values, g.guide.id));
  await g.session.net.idle(label);
}

async function choose(g, loc, text, label = g.guide.id) {
  if ((await loc.evaluate((el) => el.tagName)) === 'SELECT') {
    await loc.selectOption({ label: text });
    return;
  }
  const option = g.page.getByRole('option', { name: text, exact: true }).filter({ visible: true });
  // A MultiSelect that is not searchable lets its field box take the click that opens it (lib.pointerTarget, Task 17 fix round 1): click
  // that same point, as a person would. Every other select is clicked as before, with Playwright's own waits.
  let lands = await loc.evaluate(lib.pointerTarget);
  if (lands === 'off') {
    await loc.scrollIntoViewIfNeeded();
    lands = await loc.evaluate(lib.pointerTarget);
  }
  if (lands === 'field') {
    const box = await loc.boundingBox();
    await g.page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
  } else await loc.click();
  try {
    await option.first().waitFor({ state: 'visible', timeout: 1500 });
  } catch {
    // A searchable list may show only its first options: type to narrow it.
    const field = (await loc.evaluate((el) => el.tagName)) === 'INPUT' ? loc : loc.locator('input').first();
    if (await field.isEditable()) await field.fill(text);
    await option.first().waitFor({ state: 'visible', timeout: WAIT.anchor });
  }
  const n = await option.count();
  if (n !== 1) throw new Error(`the option "${text}" is in the list ${n} times`);
  try {
    await option.click({ timeout: 3000 });
  } catch {
    // The option keeps moving (a list inside a sliding sheet): Mantine's option submits on a click event, so fire one on it.
    await option.dispatchEvent('click');
    const field = (await loc.evaluate((el) => el.tagName)) === 'INPUT' ? loc : loc.locator('input').first();
    const anyOption = g.page.getByRole('option').filter({ visible: true });
    const until = Date.now() + WAIT.anchor;
    let took = false;
    while (!took && Date.now() < until) {
      took = (await anyOption.count()) === 0 && (await field.inputValue()) === text;
      if (!took) await g.page.waitForTimeout(100);
    }
    if (!took) {
      throw new Error(`the option "${text}" was not chosen in its field (the click event did not take)`);
    }
    say(`${label}: "${text}" chosen by event (the option kept moving)`);
  }
}

async function check(loc) {
  const done = await loc.evaluate((el) => {
    const box = el.matches('input[type=checkbox], input[type=radio]') ? el : el.querySelector('input[type=checkbox], input[type=radio]');
    if (!box) return false;
    if (!box.checked) box.click();
    return true;
  });
  if (done) return;
  // An answer group (OK, Not OK, N/A: components/AnswerButtons.tsx, Task 15): its first button, OK, unless it is pressed already.
  const ok = loc.locator('button[aria-pressed]').first();
  if ((await ok.count()) > 0) {
    if ((await ok.getAttribute('aria-pressed')) !== 'true') await ok.click();
    return;
  }
  await loc.click();
}

/** The pad's box once it has stopped moving (a dialog closing or a list changing above it can still move it); null without a size. */
async function stillBox(pad) {
  let last = await pad.boundingBox();
  for (let i = 0; i < 50; i++) {
    await sleep(100);
    const now = await pad.boundingBox();
    if (!last || !now) return now;
    if (Math.abs(now.x - last.x) < 0.5 && Math.abs(now.y - last.y) < 0.5 && Math.abs(now.width - last.width) < 0.5) return now;
    last = now;
  }
  throw new Error('the signature pad kept moving for 5 s');
}

async function sign(g, loc) {
  const pad = (await loc.evaluate((el) => el.tagName)) === 'CANVAS' ? loc : loc.locator('canvas').first();
  await pad.scrollIntoViewIfNeeded();
  const box = await stillBox(pad);
  if (!box) throw new Error('the signature pad has no size');
  const [first, ...rest] = lib.signaturePath(box);
  await g.page.mouse.move(first.x, first.y);
  await g.page.mouse.down();
  for (const p of rest) await g.page.mouse.move(p.x, p.y, { steps: 4 });
  await g.page.mouse.up();
  // A mouse drag also selects the page text it passes over (S10): a finger on a phone does not, so the picture must not show it.
  await g.page.evaluate(() => window.getSelection()?.removeAllRanges());
  // Picture fix 1 (S10): the line must be on the pad, else the picture shows an empty pad and a sign-off button that stays off.
  const inked = await pad.evaluate((c) => {
    if (!c.width || !c.height) return false;
    const { data } = c.getContext('2d').getImageData(0, 0, c.width, c.height);
    for (let i = 3; i < data.length; i += 4) if (data[i] !== 0) return true;
    return false;
  });
  if (!inked) {
    const after = await pad.boundingBox();
    const hit = await g.page.evaluate(({ x, y }) => { const e = document.elementFromPoint(x, y); return e ? `${e.tagName.toLowerCase()}${e.className && typeof e.className === 'string' ? `.${e.className.split(' ')[0]}` : ''}` : 'nothing'; },
      { x: first.x, y: first.y });
    throw new Error(`the signature did not land on the pad: drawn from y ${Math.round(first.y)} (pad at y ${Math.round(box.y)}, now ${after ? Math.round(after.y) : '?'}; ${hit} is there)`);
  }
}

/**
 * The camera already shows the guide's code (its own browser): wait until the page has read it (lib.cameraRead: its camera stopped, or the
 * page left the address it opened at), then check that the phone opened its own page for it (lib.scanLanding).
 * 0.44.0 fix 1 (tech-scan): the code can be read during the network idle of the click before, so the address the wait used to start from
 * could already be the next page's; and when that was a full load of the full app, the camera's count had started again at 0, so the wait
 * could never end. The tracker now keeps its count over a page load, and a timeout says what the camera and the page showed.
 */
async function scan(g) {
  // Capture fix 3: the predicate is a function, not a string. Playwright evaluates a string predicate in the page with eval, which the
  // app's CSP (no 'unsafe-eval') refuses once a full page load lands during the polling. lib.cameraRead stays the one rule: it is wrapped
  // here, in Node, in a function with no arguments that reads the page's own globals.
  const readCamera = new Function(`return (${lib.cameraRead})(globalThis.__cmxCamera, location.href);`);
  try {
    await g.page.waitForFunction(readCamera, undefined, { timeout: WAIT.camera, polling: 100 });
  } catch (e) {
    if (e?.name !== 'TimeoutError') throw e;
    const seen = await g.page.evaluate(() => {
      const camera = globalThis.__cmxCamera;
      const alert = document.querySelector('.mantine-Alert-root')?.textContent?.trim().slice(0, 160) || null;
      return { path: location.pathname, camera: camera ? { opened: camera.opened, live: camera.live } : null, alert };
    }).catch(() => ({ path: '?', camera: null, alert: null }));
    throw new Error(lib.scanTimeoutMessage(WAIT.camera, seen));
  }
  // Capture fix 2: ScanPage may start a full page load of the full app after reading the code, still in flight here, so the path read at
  // once could be /tech/scan (passing) or the context could be destroyed under the read. Let the load and the network settle first, and
  // read again if a load destroys the context mid-read.
  const label = `${g.guide.id}: after the code was read`;
  await g.session.net.idle(label);
  await g.page.waitForLoadState('load');
  await g.session.net.idle(label);
  let path;
  for (let attempt = 0; ; attempt++) {
    try {
      path = await g.page.evaluate(() => location.pathname);
      break;
    } catch (e) {
      if (attempt >= 4 || !/context was destroyed|navigation/i.test(String(e?.message))) throw e;
      await g.page.waitForLoadState('load');
    }
  }
  const problem = lib.scanLanding(path);
  if (problem) throw new Error(problem);
}

/**
 * A Mantine tab (`<id>-tab-<value>`) or a segmented control's choice, waited for as an anchor is (0.44.0 fix 1, lib.tabChoice): the
 * network idle after a click that navigates, or opens a dialog, can come before the page has asked for anything, so the tabs of the
 * page or dialog it brings may not be drawn yet (health-read's asset page, pm-calendars' dialog).
 */
async function tab(g, value) {
  const tabs = g.page.locator(`[role="tab"][id$=${JSON.stringify(`-tab-${value}`)}]`).filter({ visible: true });
  const inputs = g.page.locator(`.mantine-SegmentedControl-input[value=${JSON.stringify(value)}]`);
  const until = Date.now() + WAIT.anchor;
  for (;;) {
    const counts = [await tabs.count(), await inputs.count()];
    const choice = lib.tabChoice(...counts);
    if (choice === 'tab') {
      await tabs.click();
      return;
    }
    if (choice === 'segment') {
      const id = await inputs.getAttribute('id');
      await g.page.locator(`label[for=${JSON.stringify(id)}]`).click();
      return;
    }
    if (Date.now() > until) throw new Error(lib.noTabMessage(value, ...counts, WAIT.anchor));
    await sleep(100);
  }
}

/**
 * Before offline(true): load the phone's lazy parts while there is a connection (best effort). A page already holding a module or a
 * stylesheet uses it offline; with the service worker blocked, nothing else would answer.
 */
async function warmUp(g) {
  await g.page.evaluate(async (pattern) => {
    const want = new RegExp(pattern);
    try {
      const { files } = await (await fetch('/tech-precache.json', { cache: 'no-store' })).json();
      for (const f of files ?? []) {
        const path = String(f).replace(/^\//, '');
        if (!want.test(path)) continue;
        if (path.endsWith('.css')) {
          if (document.querySelector(`link[rel="stylesheet"][href="/${path}"]`)) continue;
          const link = document.createElement('link');
          link.rel = 'stylesheet';
          link.href = `/${path}`;
          document.head.appendChild(link);
        } else {
          try {
            await import(`/${path}`);
          } catch {
            // best effort
          }
        }
      }
    } catch {
      // best effort
    }
  }, WARM.source);
  await g.session.net.idle(`${g.guide.id}: loading the phone's parts before going offline`);
}

async function setOffline(g, on) {
  if (on) await warmUp(g);
  g.session.state.offline = on;
  await g.context.setOffline(on);
}

/** One capture action (Exact values "Actions"), then network idle. */
async function act(g, shotId, index, action) {
  const [name, arg, text] = action;
  const label = `${g.guide.id} shot ${shotId}, action ${index + 1} (${name}${typeof arg === 'string' ? ` ${arg}` : ''})`;
  const { page } = g;
  try {
    switch (name) {
      case 'goto': await go(g, arg, label); return;
      case 'click':
      case 'open': await (await actionTarget(page, arg, label)).click(); break;
      case 'fill': await fillField(await actionTarget(page, arg, label), actionText(g, text, true), label, text); break;
      case 'select': await choose(g, await actionTarget(page, arg, label), actionText(g, text, false), label); break;
      case 'check': await check(await actionTarget(page, arg, label)); break;
      case 'press': await page.keyboard.press(arg); break;
      case 'wait': await visibleRect(page, arg, `${label}: anchor ${arg} is not on the screen.`); break;
      case 'gone': await goneFrom(page, arg, `${label}: anchor ${arg} is still on the screen.`); break;
      case 'scroll': await scrollClear(await actionTarget(page, arg, label), label); break;
      case 'offline': await setOffline(g, arg); break;
      case 'sign': await sign(g, await actionTarget(page, arg, label)); break;
      case 'scan': await scan(g); break;
      case 'tab': await tab(g, lib.fillPath(arg, g.values, g.guide.id)); break;
      case 'back': await page.goBack(); break;
      default: throw new RunError(`${label}: ${name} is not an action.`);
    }
    await g.session.net.idle(label);
  } catch (e) {
    throw e instanceof RunError ? e : new RunError(`${label}: ${e.message}`);
  }
}

/** Focus off, mouse parked, fonts loaded, network idle (spec §10 "Determinism"). */
async function settle(g, label) {
  await g.page.evaluate(() => {
    const el = document.activeElement;
    if (el && el !== document.body && typeof el.blur === 'function') el.blur();
  });
  await g.page.mouse.move(0, 0);
  await g.page.evaluate(() => document.fonts.ready.then(() => undefined));
  await g.session.net.idle(label);
  await sleep(150);
  await layoutStill(g.page, label);
}

/**
 * Where the page stands: its scroll, its height and the visual viewport's top. Picture fix 1: on the phone the sync strip (32 px, under the
 * header) goes when a saved change has been sent; at the page's end that shortens the page and it scrolls up. Playwright reads the scroll,
 * then captures by page position, so a move between the two shifted the whole picture, fixed bars included.
 */
function layoutMark(page) {
  return page.evaluate(() => {
    const s = document.scrollingElement;
    const v = window.visualViewport;
    return [s.scrollTop, s.scrollLeft, s.scrollHeight, v ? v.pageTop : 0, v ? v.pageLeft : 0, window.innerHeight].join(',');
  });
}

/**
 * Waits until the page has stood still for three looks 100 ms apart, at most 5 s; then it says so and goes on (carry-over 7: it gave up
 * silently), and the shot's own check (takeShot) catches a move.
 */
async function layoutStill(page, label) {
  const { still } = await lib.untilSteady(() => layoutMark(page), { tries: 50, every: 100, sleep });
  if (!still) say(`${label}: the page did not stand still within 5 s; going on (the check around the picture catches a move).`);
}

/** The crop in viewport CSS pixels: the screen, the main area, the drawer, the modal, or an anchor's card plus 24 px (D37). */
async function cropRect(g, shot) {
  const name = lib.cropName(shot, g.device);
  const vp = g.page.viewportSize();
  if (name === 'page') return { x: 0, y: 0, width: vp.width, height: vp.height };
  const rectOf = (el) => { const r = el.getBoundingClientRect(); return { x: r.x, y: r.y, width: r.width, height: r.height }; };
  if (name.startsWith('region:')) {
    const anchor = name.slice('region:'.length);
    const loc = await actionTarget(g.page, anchor, `${g.guide.id} shot ${shot.id}`);
    const card = await loc.evaluate((el) => {
      const c = el.closest('.mantine-Card-root, .mantine-Paper-root') ?? el;
      const r = c.getBoundingClientRect();
      return { x: r.x, y: r.y, width: r.width, height: r.height };
    });
    return lib.padRect(card, 24);
  }
  const selector = { main: '[data-help-crop="main"]', drawer: '[data-help-crop="drawer"]', modal: '.mantine-Modal-content' }[name];
  const loc = g.page.locator(selector).filter({ visible: true });
  if ((await loc.count()) !== 1) throw new RunError(`${g.guide.id} shot ${shot.id}: the ${name} area is not on the screen once.`);
  return loc.evaluate(rectOf);
}

/**
 * A shot: settle, check its steps' anchors, crop, boxes, a lossless PNG, then the keep rule and the WebP (Exact values "Pictures"). When the
 * page moved while it was measured and taken (picture fix 1, see layoutMark), it settles and takes it again; three moves in a row fail.
 */
async function takeShot(run, g, shot) {
  const id = `${g.guide.id} shot ${shot.id}`;
  await settle(g, id);
  for (let attempt = 1; ; attempt++) {
    const before = await layoutMark(g.page);
    const taken = await measureAndTake(g, shot, id);
    const after = await layoutMark(g.page);
    if (before === after) {
      await record(run, g, shot, taken.img, sha256(taken.img.data), taken.boxes, taken.dpr);
      return;
    }
    if (attempt === 3) throw new RunError(`${id}: the page kept moving while the picture was taken (scroll, height, viewport: ${before} → ${after}).`);
    say(`${id}: the page moved while it was taken (${before} → ${after}); taking it again.`);
    await layoutStill(g.page, id);
  }
}

/** The anchors' boxes, the crop and the PNG of one shot, all from one look at the page. */
async function measureAndTake(g, shot, id) {
  const anchors = lib.stepAnchors(g.guide, shot.id);
  const rects = {};
  for (const { step, anchor } of anchors) rects[anchor] ??= await stepRect(g, step, anchor);
  const vp = g.page.viewportSize();
  let crop;
  try {
    crop = lib.roundCrop(await cropRect(g, shot), vp);
  } catch (e) {
    throw e instanceof RunError ? e : new RunError(`${id}: ${e.message}`);
  }
  const dpr = DEVICES[g.device].deviceScaleFactor;
  const boxes = {};
  for (const { step, anchor } of anchors) {
    try {
      Object.assign(boxes, lib.boxesFor({ [anchor]: rects[anchor] }, crop, dpr));
    } catch {
      throw new RunError(`${g.guide.id} step ${step}: anchor ${anchor} is outside the picture.`);
    }
  }
  const png = await g.page.screenshot({ clip: crop, animations: 'disabled', caret: 'hide', scale: 'device', type: 'png' });
  return { img: PNG.sync.read(png), boxes, dpr };
}

/** A WebP (a file or a buffer) decoded to RGBA. */
async function decode(input) {
  const { data, info } = await sharp(input).ensureAlpha().raw().toBuffer({ resolveWithObject: true });
  return { data, width: info.width, height: info.height };
}

/**
 * The share of pixels that differ between the committed WebP and the new capture's WebP, both decoded: like with like, so the encoder's
 * ringing is on both sides and only a real change counts. Null when the sizes differ.
 */
async function changedRatio(oldFile, webp) {
  const [a, b] = await Promise.all([decode(oldFile), decode(webp)]);
  if (a.width !== b.width || a.height !== b.height) return null;
  return pixelmatch(a.data, b.data, null, a.width, a.height, { threshold: lib.PIXEL_THRESHOLD }) / (a.width * a.height);
}

async function encode(img, key) {
  for (const quality of lib.WEBP.qualities) {
    const out = await sharp(img.data, { raw: { width: img.width, height: img.height, channels: 4 } }).removeAlpha().webp({ quality, effort: lib.WEBP.effort }).toBuffer();
    if (out.length <= lib.WEBP.maxBytes) return out;
  }
  throw new RunError(`${key}: the picture is still above 150 KB at WebP quality 50.`);
}

/** The keep rule and the new manifest entry; nothing is written until every guide has been captured. */
async function record(run, g, shot, img, raw, boxes, dpr) {
  const key = lib.shotKey(g.guide.id, shot.id);
  const results = run.results[g.lang];
  if (results.has(key)) throw new RunError(`${key} was captured twice.`);
  const file = lib.shotFile(g.device, g.guide.id, shot.id);
  const dir = join(HELP, 'shots', g.lang);
  const before = run.manifests[g.lang].shots[key];
  const old = before && before.file === file && existsSync(join(dir, file)) ? before : undefined;
  const next = { raw, w: img.width, h: img.height };
  // D23: an equal raw sha256 (the capture's RGBA) keeps without encoding; otherwise the new WebP is made first, and a picture of the same
  // size is measured against the committed one decoded against decoded (lib.keepDecision).
  const step = lib.keepPlan(old, next);
  const encoded = step === 'keep' ? null : await encode(img, key);
  const ratio = step === 'measure' ? await changedRatio(join(dir, file), encoded) : null;
  const decision = lib.keepDecision(old, next, ratio);
  const entry = { file, w: img.width, h: img.height, scale: dpr, boxes, raw: decision === 'keep' ? old.raw : raw };
  const webp = decision === 'keep' ? null : encoded;
  const bytes = webp ? webp.length : statSync(join(dir, file)).size;
  results.set(key, { entry, decision, webp, bytes, replaces: before && before.file !== file ? before.file : null });
}

/** The phone's outbox (IndexedDB cmms-tech, store outbox) has sent everything; never creates the database. */
async function outboxEmpty(g) {
  const until = Date.now() + WAIT.outbox;
  for (;;) {
    const states = await g.page.evaluate(async () => {
      if (!(await indexedDB.databases()).some((d) => d.name === 'cmms-tech')) return [];
      return new Promise((resolve) => {
        const open = indexedDB.open('cmms-tech');
        open.onerror = () => resolve(['unreadable']);
        open.onsuccess = () => {
          const db = open.result;
          if (!db.objectStoreNames.contains('outbox')) { db.close(); resolve([]); return; }
          const all = db.transaction('outbox', 'readonly').objectStore('outbox').getAll();
          all.onsuccess = () => { db.close(); resolve(all.result.map((x) => x.state ?? 'waiting')); };
          all.onerror = () => { db.close(); resolve(['unreadable']); };
        };
      });
    });
    if (states.length === 0) return;
    if (states.includes('failed') || states.includes('unreadable')) throw new RunError(`${g.guide.id}: the phone could not send ${states.length} saved change(s).`);
    if (Date.now() > until) throw new RunError(`${g.guide.id}: the phone still had ${states.length} change(s) to send after 60 s.`);
    await sleep(500);
  }
}

/** Back online, the outbox sent, and any drawer or modal closed by going home. */
async function afterGuide(g) {
  g.session.state.offline = false;
  await g.context.setOffline(false);
  if (g.session.user === 'none') return;
  await g.page.goto(`${APP}${g.device === 'phone' ? '/tech/' : '/'}`);
  await g.session.net.idle(`${g.guide.id}: going home`);
  if (g.device === 'phone') await outboxEmpty(g);
}

/** D47: the What's new dot and the read ticks start the same before every guide. */
async function resetHelpState(page) {
  if (!page.url().startsWith(APP)) return;
  await page.evaluate(() => { localStorage.removeItem('cmx.help.seen'); localStorage.removeItem('cmx.help.read'); });
}

/** A QR picture of the code as a raw video for Chromium's fake camera. */
function qrVideo(code) {
  const w = 640;
  const h = 480;
  const rgba = lib.qrFrame(QRCode.create(code, { errorCorrectionLevel: 'M' }).modules, w, h);
  const file = join(mkdtempSync(join(tmpdir(), 'cmx-scan-')), 'code.y4m');
  writeFileSync(file, lib.rgbaToY4m(rgba, w, h, 10));
  return file;
}

async function runScript(run, g) {
  const taken = new Set();
  const shot = async (id) => {
    const s = g.guide.capture.shots.find((x) => x.id === id);
    if (!s) throw new RunError(`${g.guide.id}: the script took shot ${id}, which capture.shots does not list.`);
    await takeShot(run, g, s);
    taken.add(id);
  };
  const { default: scenario } = await import(pathToFileURL(join(SRC, g.guide.capture.script)).href);
  await scenario({
    page: g.page, context: g.context, shot, fixtures: g.values, lang: g.lang, device: g.device,
    act: (action) => act(g, 'script', 0, action), camera: join(SRC, 'fake-camera'),
  });
  const missing = g.guide.capture.shots.filter((s) => !taken.has(s.id)).map((s) => s.id);
  if (missing.length > 0) throw new RunError(`${g.guide.id}: the script did not take shot ${missing.join(', ')}.`);
}

/** One guide (D21, D22, D47): its session, its start page, its shots, then back to a clean state. */
async function captureGuide(run, setup, guide, fixtureValues, sessions) {
  const { device, capture } = guide;
  const values = Object.fromEntries(Object.entries(capture.fixtures ?? {}).map(([local, f]) => [local, fixtureValues[f]]));
  const codes = scanArgs(guide).map((c) => lib.fillPath(c, values, guide.id));
  let session;
  let own = false;
  const key = `${capture.user}/${device}`;
  if (codes.length > 0) {
    // A guide that scans gets its own browser, whose fake camera shows its code.
    const browser = await chromium.launch({ args: [...CHROMIUM_ARGS, `--use-file-for-fake-video-capture=${qrVideo(codes[0])}`] });
    session = await openSession(run, browser, setup, device, capture.user, { own: browser });
    own = true;
  } else if (capture.user === 'none') {
    session = await openSession(run, run.browser, setup, device, 'none');
    own = true;
  } else {
    if (!sessions.has(key)) sessions.set(key, await openSession(run, run.browser, setup, device, capture.user));
    session = sessions.get(key);
  }
  session.label = `${setup.org} ${guide.id}`;
  const account = setup.users[capture.user === 'none' ? 'technician' : capture.user];
  const g = { guide, lang: setup.lang, org: setup.org, device, page: session.page, context: session.context, session, values, account };
  let done = false;
  try {
    session.state.offline = false;
    await session.context.setOffline(false);
    await resetHelpState(session.page);
    await go(g, capture.start, `${guide.id} start`);
    if (capture.script) await runScript(run, g);
    else {
      for (const shot of capture.shots) {
        for (const [i, action] of shot.do.entries()) await act(g, shot.id, i, action);
        await takeShot(run, g, shot);
      }
    }
    await afterGuide(g);
    done = true;
  } finally {
    if (done) {
      if (own) await session.close();
    } else {
      // A failed guide may leave its page offline, mid-dialog or holding unsent changes: its session is closed, and a shared one dropped,
      // so the next guide of that user and device (keep-going mode) signs in afresh. A close that fails too does not hide the guide's error.
      if (!own) sessions.delete(key);
      await session.close().catch(() => {});
    }
  }
}

// ---- the end

/** The written pictures, the new manifests and the files to delete (lib.planLanguage); budgets from the in-memory results. */
function plan(run, only) {
  const out = { langs: {}, kept: 0, rewritten: 0, added: 0, deleted: 0, writtenBytes: 0, totalBytes: 0 };
  for (const lang of LANGS) {
    const dir = join(HELP, 'shots', lang);
    const onDisk = Object.fromEntries(walk(dir).filter((p) => p.endsWith('.webp')).map((p) => [relative(dir, p), statSync(p).size]));
    const p = lib.planLanguage({ old: run.manifests[lang].shots, results: run.results[lang], only, onDisk });
    for (const k of ['kept', 'rewritten', 'added', 'writtenBytes', 'totalBytes']) out[k] += p[k];
    out.deleted += p.remove.length;
    out.langs[lang] = { dir, shots: p.shots, remove: p.remove };
  }
  return out;
}

function removeEmptyDirs(dir, keep) {
  if (!existsSync(dir)) return;
  for (const e of readdirSync(dir, { withFileTypes: true })) if (e.isDirectory()) removeEmptyDirs(join(dir, e.name), false);
  if (!keep && readdirSync(dir).length === 0) rmdirSync(dir);
}

function write(run, p, version) {
  for (const lang of LANGS) {
    const { dir, shots, remove } = p.langs[lang];
    for (const r of run.results[lang].values()) {
      if (!r.webp) continue;
      const path = join(dir, r.entry.file);
      mkdirSync(dirname(path), { recursive: true });
      writeFileSync(path, r.webp);
    }
    for (const f of remove) rmSync(join(dir, f), { force: true });
    removeEmptyDirs(dir, true);
    writeFileSync(manifestPath(lang), lib.manifestText({ version, frozenAt: lib.FROZEN_AT, shots }));
  }
}

/** D35: the search speed as the engineer of en-1 and ar-1 at 4x CPU throttling, from the `help-search` measures. */
async function speedProbe(run, orgs) {
  const times = [];
  for (const org of ['en-1', 'ar-1']) {
    const setup = orgs[org];
    const state = { offline: false };
    const context = await newContext(run, run.browser, 'desktop', setup.lang, state, { clock: false });
    try {
      const page = await context.newPage();
      const session = { context, page, state, device: 'desktop', user: 'engineer', label: `${org} speed probe` };
      session.net = trackNetwork(page);
      await signIn(session, setup.users.engineer);
      await page.goto(`${APP}/help`);
      await session.net.idle(session.label);
      const box = await actionTarget(page, 'help.search', session.label);
      const field = (await box.evaluate((el) => el.tagName)) === 'INPUT' ? box : box.locator('input').first();
      const cdp = await context.newCDPSession(page);
      await cdp.send('Emulation.setCPUThrottlingRate', { rate: 4 });
      const count = () => page.evaluate(() => performance.getEntriesByName('help-search', 'measure').length);
      for (const q of lib.PROBE_QUERIES) {
        await field.fill('');
        await sleep(400);
        const n = await count();
        await field.fill(q);
        await page.waitForFunction((k) => performance.getEntriesByName('help-search', 'measure').length > k, n, { timeout: 10_000 });
        times.push(await page.evaluate(() => performance.getEntriesByName('help-search', 'measure').at(-1).duration));
      }
      await cdp.send('Emulation.setCPUThrottlingRate', { rate: 1 });
    } finally {
      await context.close();
    }
  }
  return { p50: lib.percentile(times, 50), p95: lib.percentile(times, 95), n: times.length };
}

async function main() {
  const args = lib.parseArgs(process.argv.slice(2));
  if ('error' in args) throw new RunError(args.error, 2);
  loadInputs();
  const guides = loadGuides();
  const ids = [...guides.keys()].sort();
  if (args.only) {
    const unknown = args.only.filter((id) => !guides.has(id));
    if (unknown.length > 0) throw new RunError(`There is no guide ${unknown.join(', ')}.`, 2);
  }
  const manifests = Object.fromEntries(LANGS.map((lang) => [lang, readJson(manifestPath(lang))]));
  if (args.only) {
    // D34: re-capturing a few guides only tops up a full run of the same release.
    for (const lang of LANGS) {
      if (manifests[lang].version !== args.version) {
        throw new RunError(`--only needs both manifests at ${args.version}; shots/${lang}.json is at ${manifests[lang].version}. Run the full capture first.`, 2);
      }
    }
  }
  if (MAP_HOSTS.length === 0) throw new RunError('MAP_HOSTS is empty: the compose file names the recorded map host.');
  // The tiles are kept locally and git-ignored; without the recorded style every map guide would show a blank map.
  if (!existsSync(join(SRC, 'tiles', lib.mapStyleFile()))) throw new RunError(lib.MAP_FILES_MISSING);
  checkGuides(guides);

  await waitForHealth();
  await serverTime(); // the clock check, before anything is made
  const run = {
    browser: await chromium.launch({ args: CHROMIUM_ARGS }), manifests, results: { en: new Map(), ar: new Map() },
    refused: new Map(), missingTiles: new Set(),
  };
  const orgs = {};
  try {
    for (const org of lib.ORGS) {
      const lang = lib.orgLang(org);
      // D22: every guide of the language is this worker's or the other's, by its id's hash; its fixtures are made even under --only, so
      // the records a guide sees are numbered as in a full run.
      const assigned = lib.splitWorkers(ids, lang)[org];
      const selected = args.only ? assigned.filter((id) => args.only.includes(id)) : assigned;
      say(`${org}: setting up Demo Suit…`);
      const setup = await setUpOrganization(org, lang);
      orgs[org] = setup;
      const fixtureValues = await resolveFixtures(setup, new Set(assigned.flatMap((id) => Object.values(guides.get(id).capture.fixtures ?? {}))));
      // D21: no two guides of this run may resolve to the same record when either changes data.
      const clash = lib.claimCheck(selected.map((id) => {
        const g = guides.get(id);
        return { guide: id, fixtures: Object.values(g.capture.fixtures ?? {}).map((f) => fixtureValues[f]), mutating: lib.guideMutates(g) };
      }));
      if (clash.length > 0) throw new RunError(clash.map((m) => `${org}: ${m}`).join('\n'));
      say(`${org}: capturing ${selected.length} guide(s)…`);
      const sessions = new Map();
      try {
        for (const id of selected) {
          try {
            await captureGuide(run, setup, guides.get(id), fixtureValues, sessions);
          } catch (e) {
            if (!KEEP_GOING) throw e;
            // Nothing of the failed guide is left open: captureGuide closed the session it used (a shared one is dropped from `sessions`, so
            // the next guide of that user and device signs in afresh), and a session that failed to open closed what it had opened, a
            // scanning guide's own Chromium included (openSession, newContext).
            const [message] = failure(e);
            FAILURES.push({ org, guide: id, message });
            say(lib.keepGoingLine(org, id, message));
            // Every guide after a crashed Chromium would fail the same way: the run stops here, with what failed so far.
            if (!run.browser.isConnected()) throw new RunError(`${org}: Chromium closed during ${id}; the run cannot go on.`);
          }
        }
      } finally {
        for (const s of sessions.values()) await s.close();
      }
    }
    // Keep-going mode: a run with a failed guide writes nothing; the pictures captured in memory are dropped (no plan, write or probe).
    // fail() lists the failures above this line; a setup or fixture error, which still stops the run at once, gets the same list.
    if (FAILURES.length > 0) throw new RunError(`${FAILURES.length} guide(s) failed (listed above); nothing was written.`);

    const p = plan(run, args.only);
    const budget = lib.budgetCheck({ rewrittenMB: p.writtenBytes / MB, totalMB: p.totalBytes / MB, allowChurn: ALLOW_CHURN });
    const written = (p.writtenBytes / MB).toFixed(1);
    const total = (p.totalBytes / MB).toFixed(1);
    if (budget.stop) {
      throw new RunError(`${written} MB of pictures changed, above the 40 MB stop; nothing was written. Look at why, or run again with HELP_SHOTS_ALLOW_CHURN=1.`, 3);
    }
    write(run, p, args.version);
    const speed = await speedProbe(run, orgs);

    say(`Pictures: ${p.kept} kept, ${p.rewritten} rewritten, ${p.added} added, ${p.deleted} deleted.`);
    say(`Written: ${written} MB (a warning above ${lib.WARN_REWRITTEN_MB} MB, a stop above ${lib.STOP_REWRITTEN_MB} MB). Total: ${total} MB of ${lib.TOTAL_BUDGET_MB} MB.`);
    if (budget.warn) say(`Warning: ${written} MB of pictures changed, above ${lib.WARN_REWRITTEN_MB} MB.`);
    if (budget.over) say(`Release finding: the help pictures total ${total} MB, above the ${lib.TOTAL_BUDGET_MB} MB budget.`);
    say(`Help search: p50 ${speed.p50.toFixed(1)} ms, p95 ${speed.p95.toFixed(1)} ms at 4x throttling (${speed.n} searches).`);
    if (speed.p95 > lib.PROBE_LIMIT_MS) say(`Release finding: help search p95 is ${Math.round(speed.p95)} ms at 4x throttling.`);
    if (run.missingTiles.size > 0) say(`Map files not recorded, answered empty (${run.missingTiles.size}): ${[...run.missingTiles].slice(0, 5).join(' ')}`);
    if (run.refused.size > 0) say(`Refused requests to other hosts: ${[...run.refused].map(([o, n]) => `${o} (${n})`).join(', ')}.`);
  } finally {
    await run.browser.close();
    for (const setup of Object.values(orgs)) for (const u of Object.values(setup.users)) await u.api?.dispose();
  }
}

main().then(
  () => process.exit(0),
  (e) => fail(...failure(e)),
);
