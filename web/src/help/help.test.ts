import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import ar from '@/locales/ar.json';
import en from '@/locales/en.json';
import { readHelpSources } from '../build/helpContent';
import allowlist from './allowlist.json';
import { anchorsIn, nonLiteralAnchors, sourceFiles } from './anchors';
import { KEPT_LATIN as ARABIC_KEPT_LATIN } from './arabic';
import { validateWhatsNew } from './format';
import {
  CAPTURE_ONLY_PAGES, checkAnchors, checkLabels, checkLanguages, checkLinks, checkRoutes, checkScreens, checkShots, checkWhatsNew, checkWords, EXTRA_MODULES,
  HELP1_REASON, HELP2_REASON, KEPT_LATIN, MAX_PICTURE_KB, PICTURE_BUDGET_MB, screensOf, withHelpWords,
} from './guard';
import type { AllowEntry, Box, GuideFile, GuideStepFile, Manifest, ModuleFile, ShotEntry, WhatsNewFile } from './types';

/**
 * The help guard (0.43.0, spec §11): groups 1–5 and 7–9 over the repository's real content, the Review Focus 5 pins, and the proofs that
 * feed each check planted input and expect its exact message. Group 6, the pictures, is shots.test.ts (D5).
 */

const text = (rel: string) => readFileSync(fileURLToPath(new URL(rel, import.meta.url)), 'utf8');
const APP = text('../App.tsx');
const TECH = text('../tech/TechApp.tsx');
const TABS = {
  pm: text('../pages/pm/PmPage.tsx'),
  inventory: text('../pages/inventory/InventoryPage.tsx'),
  purchasing: text('../pages/purchasing/PurchasingPage.tsx'),
  settings: text('../pages/settings/SettingsPage.tsx'),
};

const { sources, problems } = readHelpSources(fileURLToPath(new URL('.', import.meta.url)));
const guides = sources.guides.map((g) => g.json);
const whatsNew = sources.whatsNew.map((w) => w.json);
const allow = allowlist as AllowEntry[];
const screens = screensOf(APP, TECH, TABS);
const source = sourceFiles(Object.entries(import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx'], { query: '?raw', import: 'default', eager: true }) as Record<string, string>)
  .map(([path, body]) => ({ path, text: body })));
const fixtureNames = Object.keys(JSON.parse(text('../../../scripts/help-shots/fixtures.json')) as Record<string, unknown>).filter((k) => k !== '//');
const enAll = withHelpWords(en, sources.words.en);
const arAll = withHelpWords(ar, sources.words.ar);

describe('the guard over the real content', () => {
  it('reads the help folder without a problem, and reads enough of everything that an empty input cannot pass', () => {
    expect(problems).toEqual([]);
    expect(guides.length).toBeGreaterThanOrEqual(12);
    expect(sources.modules).toHaveLength(25);
    expect(source.length).toBeGreaterThan(100);
    expect(fixtureNames).toContain('job-first-technician');
    // Help 2's guides empty the allowlist down to a few entries (P7); Task 20 pins the exact ones.
    expect(allow.length).toBeGreaterThanOrEqual(3);
  });

  it('finds every screen of App.tsx\'s AppLayout and of TechApp.tsx (group 1, Review Focus 5)', () => {
    expect(screens.length).toBeGreaterThanOrEqual(135);
    for (const s of ['/', '/pm/review', '/inventory/cycle-counts', '/purchasing/proposal', '/settings/users', '/settings/devices', '/inventory/tools', '/map', '/help/:id', '/tech/jobs/:id', '/tech/help']) {
      expect(screens, `${s} is a screen`).toContain(s);
    }
    // F28: /login is also an AppLayout child, so it is a screen; the signed-out pages outside AppLayout are not.
    for (const s of ['/trust', '/operator', '/work-orders/:id/print', '/labels', '*', '/confirm-email', '/set-password', '/q/:type/:id', '/settings/*', '/pm/:tab', '/inventory/:tab', '/purchasing/:tab']) {
      expect(screens, `${s} is not a screen`).not.toContain(s);
    }
    expect(screens.filter((s) => !s.startsWith('/'))).toEqual([]);
    expect(new Set(screens).size).toBe(screens.length);
    expect([...screens].sort()).toEqual(screens);
  });

  it('gives every screen a guide or an allowlist entry, with no stale entry (group 1)', () => {
    expect(checkScreens(screens, guides, allow)).toEqual([]);
  });

  it('keeps the allowlist sorted, with the permanent entries and Help 2\'s desktop screens (D6)', () => {
    expect(allow.map((e) => e.screen)).toEqual([...allow.map((e) => e.screen)].sort());
    const permanent: Record<string, string> = {
      '/login': 'A signed-in redirect to the page asked for; it has nothing to explain.',
      '/register': 'A signed-in redirect to the page asked for; it has nothing to explain.',
      '/soon/:module': 'A placeholder for modules not built yet; it has nothing to explain.',
    };
    for (const e of allow) {
      const want = permanent[e.screen] ?? HELP2_REASON;
      expect({ screen: e.screen, reason: e.reason }).toEqual({ screen: e.screen, reason: want });
    }
    for (const s of Object.keys(permanent)) expect(allow.map((e) => e.screen)).toContain(s);
  });

  it('keeps only the three permanent allowlist entries', () => {
    expect(allow.map((e) => e.screen).sort()).toEqual(['/login', '/register', '/soon/:module']);
    for (const e of allow) {
      expect(e.reason).not.toBe(HELP1_REASON);
      expect(e.reason).not.toBe(HELP2_REASON);
      expect(e.reason.startsWith('Help 1 ')).toBe(false);
      expect(e.reason.startsWith('Help 2 ')).toBe(false);
    }
  });

  it('has no allowlist entry left for a Help 1 guide task: every phone screen has its guide (D6)', () => {
    expect(allow.filter((e) => e.reason === HELP1_REASON).map((e) => e.screen)).toEqual([]);
  });

  it('names only routes that are screens, and doItNow and capture paths that match one (group 2)', () => {
    expect(checkRoutes(screens, guides)).toEqual([]);
  });

  it('names only anchors that are in the source once, each a literal (group 3)', () => {
    expect(checkAnchors(guides, anchorsIn(source), nonLiteralAnchors(source))).toEqual([]);
  });

  it('has both languages, Arabic in the Arabic and none in the English (group 4)', () => {
    expect(checkLanguages(guides, sources.modules, whatsNew)).toEqual([]);
  });

  it('names only labels both locale files hold, without a placeholder (group 5)', () => {
    expect(checkLabels(guides, sources.modules, whatsNew, enAll, arAll)).toEqual([]);
  });

  it('keeps the writing rules and the warning notes (group 7)', () => {
    expect(checkWords(guides)).toEqual([]);
  });

  it('puts a warning on every step of every permits guide (D4, Task 11)', () => {
    const permits = guides.filter((g) => g.module === 'permits');
    expect(permits.length).toBeGreaterThanOrEqual(6);
    const notWarned = permits.flatMap((g) => g.steps.map((s, i) => ({ guide: g.id, step: i + 1, note: s.note }))).filter((s) => s.note !== 'warning');
    expect(notWarned).toEqual([]);
  });

  it('warns on both register steps of rep-safety-people, on the permits and locks shots (Task 16)', () => {
    const g = guides.find((x) => x.id === 'rep-safety-people');
    const registers = (g?.steps ?? []).filter((s) => s.anchor === 'rep.run.table' && (s.shot === 'permits' || s.shot === 'locks'));
    expect(registers.map((s) => [s.shot, s.note])).toEqual([['permits', 'warning'], ['locks', 'warning']]);
  });

  it('never pictures a new API key: adm-api-keys has an unpictured, warned key step and never presses Make key (Task 18, E8)', () => {
    const g = guides.find((x) => x.id === 'adm-api-keys');
    expect(g, 'adm-api-keys is missing').toBeDefined();
    const keyStep = g!.steps.filter((s) => s.shot === null && typeof s.noShot === 'string' && s.noShot.length > 0 && s.note === 'warning');
    expect(keyStep).toHaveLength(1);
    const presses = g!.capture.shots.flatMap((s) => s.do).filter((a) => a[0] === 'click' && a[1] === 'settings.api-keys.make');
    expect(presses).toEqual([]);
    expect(g!.capture.script).toBeUndefined();
  });

  it('puts a warning on every step of adm-permits, the permit types, hazards and isolation points (Task 18, D4)', () => {
    const g = guides.find((x) => x.id === 'adm-permits');
    expect(g, 'adm-permits is missing').toBeDefined();
    expect(g!.steps.length).toBeGreaterThan(0);
    expect(g!.steps.map((s, i) => ({ step: i + 1, note: s.note })).filter((s) => s.note !== 'warning')).toEqual([]);
  });

  it('links only to what exists (group 8)', () => {
    expect(checkLinks(guides, sources.paths, sources.modules, whatsNew, fixtureNames)).toEqual([]);
  });

  it('has well-formed What\'s new files (group 9)', () => {
    expect(checkWhatsNew(sources.whatsNew)).toEqual([]);
  });

  it('leaves no test switched off under src/help or src/build (preflight §2c #1)', () => {
    const tests = import.meta.glob(['/src/help/**/*.test.ts', '/src/help/**/*.test.tsx', '/src/build/**/*.test.ts'], { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
    expect(Object.keys(tests).length).toBeGreaterThan(20);
    // Spelled in parts, so this file's own source does not match it.
    const off = new RegExp(['\\b(?:it|test|describe)\\.(?:to', 'do|sk', 'ip|on', 'ly)\\b'].join(''));
    expect(Object.entries(tests).filter(([, body]) => off.test(body)).map(([path]) => path)).toEqual([]);
  });
});

describe('the constants', () => {
  it('keeps one kept-Latin list, arabic.ts\'s, holding every KeptLatin word of the server\'s Arabic coverage test (D7)', () => {
    expect(KEPT_LATIN).toBe(ARABIC_KEPT_LATIN);
    const cs = text('../../../server/FourC.Cmms.Tests/ArabicCoverageTests.cs');
    const server = [...(/KeptLatin\s*=\s*\[([^\]]*)\]/.exec(cs)?.[1] ?? '').matchAll(/"([^"]+)"/g)].map((m) => m[1]);
    expect(server.length).toBeGreaterThan(10);
    expect(server.filter((w) => !KEPT_LATIN.includes(w))).toEqual([]);
  });

  it('keeps the picture budget and size limit of the capture (scripts/help-shots/lib.mjs, read as text)', () => {
    expect(PICTURE_BUDGET_MB).toBe(60); // E19: 60 MB from 0.44.0
    const lib = text('../../../scripts/help-shots/lib.mjs');
    expect(Number(/export const TOTAL_BUDGET_MB = (\d+(?:\.\d+)?);/.exec(lib)?.[1])).toBe(PICTURE_BUDGET_MB);
    expect(/maxBytes:\s*(\d+)\s*\*\s*1024\b/.exec(lib)?.[1]).toBe(String(MAX_PICTURE_KB));
  });

  it('lists the extra modules of D27 in order, and the reasons of D6', () => {
    expect(EXTRA_MODULES).toEqual(['failure-modes', 'asset-health', 'permits', 'maps', 'settings', 'account', 'tech', 'help']);
    expect(HELP2_REASON).toBe('Help 2 (0.44.0) writes the guide for this screen.');
    expect(HELP1_REASON).toBe('Help 1 guide task writes the guide for this screen.');
  });
});

// ---------------------------------------------------------------------------------------------------------------------------------------
// The proofs: planted input, exact messages.

const step = (en: string, ar: string, more: Partial<GuideStepFile> = {}): GuideStepFile => ({ text: { en, ar }, shot: null, noShot: 'The text says it all here.', ...more });
const planted = (over: Partial<GuideFile> = {}): GuideFile => ({
  schema: 1, id: 'tech-x', kind: 'task', device: 'phone', module: 'tech', roles: ['technician'], since: '0.43.0', routes: ['/tech/sync'], permissions: [],
  offline: true, title: { en: 'Do the thing', ar: 'نفّذ المهمة' }, summary: { en: 'Do the thing on the phone.', ar: 'نفّذ المهمة على الهاتف.' },
  keywords: { en: ['thing'], ar: ['مهمة'] },
  steps: [step('Tap Start.', 'اضغط بدء.', { anchor: 'tech.one', shot: 'job', noShot: undefined }), step('Tap Finish.', 'اضغط إنهاء.', { anchor: 'tech.two' })],
  related: [], capture: { user: 'technician', start: '/tech', shots: [{ id: 'job', do: [['wait', 'tech.one']] }] },
  ...over,
});
const inSource = (...anchors: string[]) => new Map(anchors.map((a) => [a, ['src/a.tsx']]));

describe('proof: the screens (group 1)', () => {
  const tech = '<Routes><Route path="/tech" element={<MyJobsPage />} /><Route path="*" element={<MyJobsPage />} /></Routes>';

  it('flags a planted route inside a planted AppLayout that has no guide', () => {
    const app = `<Routes>
      <Route path="labels" element={<LabelsPage />} />
      <Route element={<AppLayout />}>
        <Route index element={<HomePage />} />
        <Route path="planted" element={<PlantedPage />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>`;
    const s = screensOf(app, tech, TABS);
    expect(s).toEqual(['/', '/planted', '/tech']);
    expect(checkScreens(s, [planted({ routes: ['/tech'] })], [{ screen: '/', reason: HELP2_REASON }]))
      .toEqual(['Screen /planted has no guide. Add one, or an allowlist entry with a reason.']);
  });

  it('flags a route planted in the real App.tsx, against the real guides and allowlist', () => {
    const home = '<Route index element={<HomePage />} />';
    expect(APP).toContain(home);
    const app = APP.replace(home, `${home}\n        <Route path="planted" element={<HomePage />} />`);
    expect(checkScreens(screensOf(app, TECH, TABS), guides, allow)).toEqual(['Screen /planted has no guide. Add one, or an allowlist entry with a reason.']);
  });

  it('joins nested routes to their parents, expands the tab routes, and reads only AppLayout\'s own attributes', () => {
    const app = `<Route element={<AppLayout />}>
      <Route path="outer" element={<Outer />}>
        <Route index element={<OuterHome />} />
        <Route element={<Inner path="decoy" index />} path="inner" />
        <Route path="/absolute" element={<Abs />} />
      </Route>
      <Route path="pm/:tab" element={<PmPage />} />
      <Route path="purchasing/:tab" element={<PurchasingPage />} />
      <Route path="settings/*" element={<SettingsPage />} />
      <Route path="other/:tab" element={<Other />} />
    </Route>`;
    const s = screensOf(app, tech, TABS);
    expect(s).toContain('/outer');
    expect(s).toContain('/outer/inner');
    expect(s).toContain('/absolute');
    expect(s).toContain('/pm/schedules');
    expect(s).toContain('/purchasing/companies');
    expect(s).toContain('/settings/organization');
    expect(s).toContain('/other/:tab');
    expect(s).not.toContain('/decoy');
    expect(s.filter((x) => x.startsWith('/settings/')).length).toBeGreaterThanOrEqual(35);
    expect(s).not.toContain('/outer/inner/decoy');
  });

  it('refuses to guess: no AppLayout route, or a tab list it cannot read, throws', () => {
    expect(() => screensOf('<Routes><Route path="a" element={<A />} /></Routes>', tech, TABS)).toThrow('AppLayout');
    expect(() => screensOf(APP, TECH, { ...TABS, pm: 'const NOT_TABS = [];' })).toThrow('/pm');
  });

  it('flags stale allowlist entries and short reasons', () => {
    expect(checkScreens(screens, guides, [...allow, { screen: '/tech/sync', reason: HELP1_REASON }]))
      .toEqual(['Allowlist entry /tech/sync is stale: the screen has a guide now.']);
    expect(checkScreens(screens, guides, [...allow, { screen: '/gone', reason: HELP2_REASON }]))
      .toEqual(['Allowlist entry /gone is stale: the screen no longer exists.']);
    // /soon/:module stays on the allowlist for good (a placeholder page), so Help 2's guides, which delete entries such as /map, leave this proof alone.
    const short = allow.map((e) => (e.screen === '/soon/:module' ? { ...e, reason: 'Later, maybe.' } : e));
    expect(checkScreens(screens, guides, short)).toEqual(['Allowlist entry /soon/:module needs a reason of at least 15 characters with a space.']);
    const noSpace = allow.map((e) => (e.screen === '/soon/:module' ? { ...e, reason: 'Help-2-writes-the-guide' } : e));
    expect(checkScreens(screens, guides, noSpace)).toEqual(['Allowlist entry /soon/:module needs a reason of at least 15 characters with a space.']);
  });
});

describe('proof: the routes (group 2)', () => {
  const s = ['/tech', '/tech/sync', '/tech/jobs/:id', '/help/path/:role', '/login'];

  it('passes routes that are screens, a doItNow that matches one, and capture paths with fixture placeholders and queries', () => {
    const g = planted({ doItNow: '/help/path/engineer', capture: { user: 'none', start: '/login?next=%2Ftech%2F', shots: [{ id: 'job', do: [['goto', '/tech/jobs/{job}']] }] } });
    expect(checkRoutes(s, [g])).toEqual([]);
  });

  it('flags a dead route, a doItNow that matches nothing and a goto to nowhere', () => {
    const g = planted({ routes: ['/tech/sync', '/tech/job/:id'], doItNow: '/help/nowhere', capture: { user: 'technician', start: '/tech', shots: [{ id: 'job', do: [['wait', 'tech.one'], ['goto', '/tech/gone']] }] } });
    expect(checkRoutes(s, [g])).toEqual([
      'tech-x: route /tech/job/:id is not a screen.',
      'tech-x: doItNow /help/nowhere matches no screen.',
      'tech-x shot job action 2: goto /tech/gone matches no screen.',
    ]);
  });

  it('lists the capture-only pages: the print sheets and the labels page, outside AppLayout (P14)', () => {
    expect(CAPTURE_ONLY_PAGES).toEqual(['/work-orders/:id/print', '/permits/:id/print', '/purchasing/orders/:id/print', '/labels']);
    expect(Object.isFrozen(CAPTURE_ONLY_PAGES)).toBe(true);
    for (const p of CAPTURE_ONLY_PAGES) expect(screens, `${p} is not a screen`).not.toContain(p);
  });

  it('lets a capture start on or go to a capture-only page', () => {
    const g = planted({ device: 'desktop', offline: undefined, routes: ['/tech/sync'],
      capture: { user: 'engineer', start: '/labels', shots: [{ id: 'sheet', do: [['goto', '/work-orders/{wo}/print'], ['goto', '/purchasing/orders/{po}/print?copy=1']] }] } });
    expect(checkRoutes(s, [g])).toEqual([]);
  });

  it('refuses a capture-only page as a guide\'s route or its doItNow', () => {
    const g = planted({ device: 'desktop', offline: undefined, routes: ['/tech/sync', '/permits/:id/print'], doItNow: '/labels' });
    expect(checkRoutes(s, [g])).toEqual(['tech-x: route /permits/:id/print is not a screen.', 'tech-x: doItNow /labels matches no screen.']);
  });
});

describe('proof: the anchors (group 3)', () => {
  it('flags a dead anchor', () => {
    const g = planted({ steps: [step('Tap Start.', 'اضغط بدء.', { anchor: 'tech.one' }), step('Tap Finish.', 'اضغط إنهاء.', { anchor: 'tech.nothing' })] });
    expect(checkAnchors([g], inSource('tech.one'), [])).toEqual(['tech-x step 2: anchor tech.nothing is not in the source.']);
  });

  it('flags a dead anchor in a capture action and a crop, an anchor twice and an anchor that is not a literal', () => {
    const g = planted({ capture: { user: 'technician', start: '/tech', shots: [{ id: 'job', crop: 'region:tech.box', do: [['goto', '/tech'], ['wait', 'tech.one'], ['click', 'tech.gone']] }] } });
    const found = new Map([['tech.one', ['src/a.tsx', 'src/b.tsx']], ['tech.two', ['src/a.tsx']]]);
    expect(checkAnchors([g], found, ['src/a.tsx:12'])).toEqual([
      'tech-x shot job action 3: anchor tech.gone is not in the source.',
      'tech-x shot job crop: anchor tech.box is not in the source.',
      'Anchor tech.one appears 2 times in the source (src/a.tsx, src/b.tsx); each anchor must be unique.',
      'src/a.tsx:12: data-help must be a literal string.',
    ]);
  });

  it('flags steps of one shot that box the same anchor, each set once with all its step numbers (picture fix 1, S2)', () => {
    const g = planted({
      steps: [
        step('Tap Start.', 'اضغط بدء.', { anchor: 'tech.one', shot: 'job', noShot: undefined }),
        step('Read the status.', 'اقرأ الحالة.', { anchor: 'tech.one', shot: 'job', noShot: undefined }),
        step('Read the time.', 'اقرأ الوقت.', { anchor: 'tech.two', shot: 'job', noShot: undefined }),
        step('Stop if it ends.', 'توقّف إن انتهى.', { anchor: 'tech.one', shot: 'job', noShot: undefined }),
        step('Tap Finish.', 'اضغط إنهاء.', { anchor: 'tech.two', shot: 'done', noShot: undefined }),
        step('Read the time again.', 'اقرأ الوقت مرة أخرى.', { anchor: 'tech.two', shot: 'done', noShot: undefined }),
        step('Only explains.', 'للشرح فقط.', { shot: 'done', noShot: undefined }),
        step('Only explains too.', 'للشرح أيضًا.', { shot: 'done', noShot: undefined }),
      ],
    });
    expect(checkAnchors([g], inSource('tech.one', 'tech.two'), [])).toEqual([
      'tech-x steps 1, 2 and 4: shot job boxes anchor tech.one for each of them; box each step\'s own control, or name no anchor on a step that only explains.',
      'tech-x steps 5 and 6: shot done boxes anchor tech.two for each of them; box each step\'s own control, or name no anchor on a step that only explains.',
    ]);
    // One anchor on two different shots is two boxes, one per picture: allowed.
    const apart = planted({ steps: [step('Tap Start.', 'اضغط بدء.', { anchor: 'tech.one', shot: 'job', noShot: undefined }), step('Tap it again.', 'اضغط مرة أخرى.', { anchor: 'tech.one', shot: 'done', noShot: undefined })] });
    expect(checkAnchors([apart], inSource('tech.one'), [])).toEqual([]);
  });
});

describe('proof: the languages (group 4)', () => {
  it('flags a guide missing Arabic', () => {
    expect(checkLanguages([planted({ title: { en: 'Do the thing', ar: '' } })], [], [])).toEqual(['tech-x: Arabic missing in title.']);
    expect(checkLanguages([planted({ steps: [step('Tap Start.', ' ')] })], [], [])).toEqual(['tech-x: Arabic missing in step 1 text.']);
    expect(checkLanguages([planted({ keywords: { en: ['thing'], ar: [] } })], [], [])).toEqual(['tech-x: Arabic missing in keywords.']);
  });

  it('flags an Arabic text that is really English', () => {
    expect(checkLanguages([planted({ steps: [step('Tap Start work then Finish.', 'Tap Start work then Finish')] })], [], []))
      .toEqual(['tech-x step 1: the Arabic is mostly English (0 % Arabic letters).']);
    expect(checkLanguages([planted({ keywords: { en: ['thing'], ar: ['مهمة', 'offline'] } })], [], []))
      .toEqual(['tech-x keyword 2: the Arabic is mostly English (0 % Arabic letters).']);
    expect(checkLanguages([planted({ keywords: { en: ['thing', 'مهمة'], ar: ['مهمة'] } })], [], []))
      .toEqual(['tech-x keyword 2: the English contains Arabic letters.']);
  });

  it('passes Arabic with kept-Latin words, labels and marks, and text with no letters', () => {
    expect(checkLanguages([planted({ steps: [step('Tap QR, then PM, 5 kW.', 'اضغط QR ثم PM 5 kW')] })], [], [])).toEqual([]);
    expect(checkLanguages([planted({ steps: [step('Tap **[[tech.myJobs]]**.', 'اضغط **[[tech.myJobs]]**.'), step('42', '42')] })], [], [])).toEqual([]);
  });

  it('flags Arabic letters in the English, and the same rules in modules.json and What\'s new', () => {
    expect(checkLanguages([planted({ steps: [step('Tap اضغط.', 'اضغط.')] })], [], [])).toEqual(['tech-x step 1: the English contains Arabic letters.']);
    const mod: ModuleFile = { key: 'tech', icon: 'IconDeviceMobile', title: { en: 'Phone', ar: '' }, text: { en: 'The phone app.', ar: 'تطبيق الهاتف.' } };
    const wn: WhatsNewFile = { version: '0.43.0', date: '2026-12-07', items: [{ roles: ['technician'], title: { en: 'Help', ar: 'المساعدة' }, text: { en: 'Help is here.', ar: 'Help is here' } }] };
    expect(checkLanguages([], [mod], [wn])).toEqual([
      'Module tech: Arabic missing in title.',
      'What\'s new 0.43.0 item 1 text: the Arabic is mostly English (0 % Arabic letters).',
    ]);
  });
});

describe('proof: the labels (group 5)', () => {
  const plain = { text: { en: 'Done', ar: 'تم' }, shot: null, noShot: 'The text says it all here.' };

  it('passes a label both locale files hold', () => {
    const g = planted({ steps: [{ ...plain, text: { en: 'Tap **[[woStatus.InProgress]]**.', ar: 'اضغط **[[woStatus.InProgress]]**.' } }] });
    expect(checkLabels([g], [], [], enAll, arAll)).toEqual([]);
  });

  it('flags a label with a placeholder, and one a locale file lacks', () => {
    const files = (v: string) => ({ x: { many: v, one: 'One job' } });
    const g = planted({ steps: [{ ...plain, text: { en: 'See **[[x.many]]** and [[x.gone]].', ar: 'انظر **[[x.many]]**.' } }] });
    expect(checkLabels([g], [], [], files('{{count}} jobs'), files('{{count}} أعمال'))).toEqual([
      'tech-x step 1: label x.many has a placeholder, which a label token cannot fill.',
      'tech-x step 1: label x.gone is not in en.json.',
      'tech-x step 1: label x.gone is not in ar.json.',
    ]);
  });

  it('checks the labels of fill and select texts, a string or each side of { en, ar } (E41)', () => {
    const g = planted({ steps: [plain], capture: { user: 'technician', start: '/tech', shots: [{ id: 'job', do: [['fill', 'tech.one', { en: '[[x.one]]', ar: '[[x.gone]]' }], ['select', 'tech.two', '[[x.lost]]']] }] } });
    expect(checkLabels([g], [], [], { x: { one: 'One' } }, { x: { one: 'واحد' } })).toEqual([
      'tech-x shot job action 1: label x.gone is not in en.json.',
      'tech-x shot job action 1: label x.gone is not in ar.json.',
      'tech-x shot job action 2: label x.lost is not in en.json.',
      'tech-x shot job action 2: label x.lost is not in ar.json.',
    ]);
  });

  it('resolves help words added under help, without overwriting the shell\'s own words', () => {
    const merged = withHelpWords({ help: { title: 'Shell' }, other: 'x' }, { title: 'Words', more: { deep: 'Deep' } });
    expect(merged).toEqual({ help: { title: 'Shell', more: { deep: 'Deep' } }, other: 'x' });
  });
});

describe('proof: the words (group 7)', () => {
  it('flags "please", "click" on the phone and "انقر", and passes a word that only contains a banned one', () => {
    expect(checkWords([planted({ steps: [step('Please tap Start.', 'اضغط بدء.')] })])).toEqual(['tech-x step 1: "please" is not used in guides.']);
    expect(checkWords([planted({ steps: [step('Click Start.', 'انقر بدء.')] })])).toEqual([
      'tech-x step 1: phone English says "click"; use "Tap".',
      'tech-x step 1: Arabic phone text says "انقر"; use "اضغط".',
    ]);
    expect(checkWords([planted({ steps: [step('Adjust the time, then tap [[tech.justNow]].', 'اضبط الوقت.')] })])).toEqual([]);
    expect(checkWords([planted({ device: 'desktop', steps: [step('Click Save.', 'انقر حفظ.')] })])).toEqual([
      'tech-x step 1: English says "click"; use "Select" or "Press".',
      'tech-x step 1: Arabic text says "انقر"; use "اضغط" or "اختر".',
    ]);
  });

  it('flags "tap" in a desktop guide only (P3), next to Help 1\'s "click" and "انقر" rules', () => {
    const texts = [step('Click Save.', 'اضغط حفظ.'), step('Tap Save.', 'اضغط حفظ.'), step('Select Save.', 'انقر على حفظ.')];
    expect(checkWords([planted({ device: 'desktop', offline: undefined, steps: texts })])).toEqual([
      'tech-x step 1: English says "click"; use "Select" or "Press".',
      'tech-x step 2: English says "tap"; use "Select" or "Press".',
      'tech-x step 3: Arabic text says "انقر"; use "اضغط" or "اختر".',
    ]);
    expect(checkWords([planted({ steps: texts })])).toEqual([
      'tech-x step 1: phone English says "click"; use "Tap".',
      'tech-x step 3: Arabic phone text says "انقر"; use "اضغط".',
    ]);
  });

  it('reads "tap" as a whole word in any case and form, in titles and summaries too', () => {
    const desktop = (en: string) => checkWords([planted({ device: 'desktop', offline: undefined, steps: [step(en, 'اختر حفظ.')] })]);
    for (const en of ['TAP Save.', 'It taps the row.', 'Once tapped, it opens.', 'Tapping it opens the row.']) {
      expect(desktop(en), en).toEqual(['tech-x step 1: English says "tap"; use "Select" or "Press".']);
    }
    for (const en of ['Use the tape measure.', 'Fit the tapered pin.', 'Open the stopcock on the tapline.']) expect(desktop(en), en).toEqual([]);
    expect(desktop('Select **Assets**, then press [[common.save]].')).toEqual([]);
    expect(checkWords([planted({ device: 'desktop', offline: undefined, title: { en: 'Tap to save', ar: 'احفظ' }, steps: [step('Select Save.', 'اختر حفظ.')] })]))
      .toEqual(['tech-x title: English says "tap"; use "Select" or "Press".']);
  });

  it('flags a safety step without a warning note (D4), and every step of a permits guide (D27)', () => {
    const safety = (note?: 'warning' | 'info') => planted({ steps: [step('Tap Apply.', 'اضغط تطبيق.', { anchor: 'tech.safety.apply', note })] });
    expect(checkWords([safety()])).toEqual(['tech-x step 1: a permit, lock-out or safety step needs a warning note.']);
    expect(checkWords([safety('info')])).toEqual(['tech-x step 1: a permit, lock-out or safety step needs a warning note.']);
    expect(checkWords([safety('warning')])).toEqual([]);
    expect(checkWords([planted({ module: 'permits', steps: [step('Tap Next.', 'اضغط التالي.', { note: 'warning' }), step('Tap Done.', 'اضغط تم.')] })]))
      .toEqual(['tech-x step 2: a permit, lock-out or safety step needs a warning note.']);
  });
});

describe('proof: the links (group 8)', () => {
  const paths = { technician: ['tech-x'], engineer: ['tech-x'], storekeeper: ['tech-x'], admin: ['tech-x'] };
  const mod = (key: string): ModuleFile => ({ key, icon: 'IconHelp', title: { en: key, ar: 'وحدة' }, text: { en: key, ar: 'وحدة' } });
  const starter = planted({ id: 'start-x', kind: 'start', roles: ['technician', 'engineer', 'storekeeper', 'admin'] });

  it('passes guides that link to what exists', () => {
    expect(checkLinks([planted(), starter], paths, [mod('tech')], [], [])).toEqual([]);
  });

  it('flags every broken link', () => {
    const g = planted({ module: 'nowhere', related: ['tech-gone'], capture: { user: 'technician', fixtures: { job: 'job-gone' }, start: '/tech', shots: [{ id: 'job', do: [] }] } });
    const wn: WhatsNewFile = { version: '0.41.0', date: '2026-12-06', items: [{ roles: ['technician'], title: { en: 'A', ar: 'أ' }, text: { en: 'A.', ar: 'أ.' } }, { roles: ['technician'], title: { en: 'B', ar: 'ب' }, text: { en: 'B.', ar: 'ب.' }, guide: 'tech-old' }] };
    const noStorekeeper = planted({ id: 'start-x', kind: 'start', roles: ['technician', 'engineer', 'admin'] });
    expect(checkLinks([g, noStorekeeper], { ...paths, technician: ['tech-x', 'tech-y'] }, [mod('tech'), mod('telemetry')], [wn], ['job-first-technician'])).toEqual([
      'tech-x: related guide tech-gone does not exist.',
      'paths.json technician: guide tech-y does not exist.',
      'What\'s new 0.41.0 item 2: guide tech-old does not exist.',
      'Role storekeeper has no start guide.',
      'Module telemetry is neither a menu module nor an extra.',
      'tech-x: module nowhere is not in modules.json.',
      'tech-x: fixture job-gone is not in fixtures.json.',
    ]);
  });
});

describe('proof: What\'s new (group 9)', () => {
  it('reports validateWhatsNew\'s messages, the file-name rule among them, and adds nothing of its own for plain text', () => {
    const json: WhatsNewFile = { version: '0.43.0', date: '2026-12-07', items: [{ roles: ['technician'], title: { en: 'Help', ar: 'المساعدة' }, text: { en: 'Help.', ar: 'مساعدة.' } }] };
    expect(checkWhatsNew([{ name: '0.43.0.json', json }])).toEqual([]);
    const wrong = checkWhatsNew([{ name: '0.43.json', json }]);
    expect(wrong).toEqual(validateWhatsNew(json, 'whats-new/0.43.json'));
    expect(wrong.join('\n')).toContain('whats-new/0.43.json: file name');
  });

  it('flags ** and [[ in an item\'s title or text, in either language, because What\'s new shows plain text (R2)', () => {
    const json: WhatsNewFile = { version: '0.43.0', date: '2026-12-07', items: [
      { roles: ['technician'], title: { en: '**Help** on the phone', ar: 'المساعدة على الهاتف' }, text: { en: 'Help.', ar: 'اضغط **[[tech.help]]**.' } },
      { roles: ['technician'], title: { en: 'Maps', ar: 'الخرائط' }, text: { en: 'Tap [[map.title]].', ar: 'الخريطة.' } },
      { roles: ['technician'], title: { en: 'Rates', ar: 'المعدلات' }, text: { en: 'Two * three [A].', ar: 'اثنان * ثلاثة [أ].' } },
    ] };
    expect(validateWhatsNew(json, 'whats-new/0.43.0.json')).toEqual([]);
    expect(checkWhatsNew([{ name: '0.43.0.json', json }])).toEqual([
      'What\'s new 0.43.0 item 1 title: the English has "**", which What\'s new shows as typed; write plain text.',
      'What\'s new 0.43.0 item 1 text: the Arabic has "**" and "[[", which What\'s new shows as typed; write plain text.',
      'What\'s new 0.43.0 item 2 text: the English has "[[", which What\'s new shows as typed; write plain text.',
    ]);
  });
});

describe('proof: the pictures (group 6, run for real in shots.test.ts)', () => {
  const entry = (anchors: string[]): ShotEntry => ({
    file: 'phone/tech-x/job.webp', w: 360, h: 640, scale: 2, boxes: Object.fromEntries(anchors.map((a): [string, Box] => [a, [1, 2, 3, 4]])), raw: 'a'.repeat(64),
  });
  const manifest = (shots: Manifest['shots']): Manifest => ({ version: '0.43.0', frozenAt: '2026-12-07T07:00:00Z', shots });
  const g = planted({ steps: [step('Tap Start.', 'اضغط بدء.', { anchor: 'tech.one', shot: 'job', noShot: undefined })] });

  it('flags a missing picture', () => {
    const both = { en: manifest({ 'tech-x/job': entry(['tech.one']) }), ar: manifest({ 'tech-x/job': entry(['tech.one']) }) };
    expect(checkShots([g], both, (lang) => (lang === 'en' ? null : { bytes: 1000 }))).toEqual(['tech-x step 1: picture en/phone/tech-x/job.webp is missing.']);
  });

  it('flags a shot with no entry, an anchor with no box, a picture over 150 KB, a total over 60 MB and an entry no guide uses', () => {
    const m = { en: manifest({ 'tech-x/job': entry([]), 'tech-old/x': { ...entry([]), file: 'phone/tech-old/x.webp' } }), ar: manifest({}) };
    const sizes: Record<string, number> = { 'phone/tech-x/job.webp': 162 * 1024, 'phone/tech-old/x.webp': 61.2 * 1024 * 1024 };
    expect(checkShots([g], m, (lang, path) => (lang === 'en' ? { bytes: sizes[path] } : null))).toEqual([
      'tech-x step 1: picture en/phone/tech-x/job.webp has no box for anchor tech.one.',
      'tech-x step 1: shot job has no picture in ar.',
      'Picture en/phone/tech-x/job.webp is 162 KB; the limit is 150 KB.',
      'Picture en/phone/tech-old/x.webp is 62669 KB; the limit is 150 KB.',
      'Help pictures total 61.4 MB; the budget is 60 MB.',
      'Manifest en entry tech-old/x is used by no guide.',
    ]);
  });

  it('passes a picture of exactly 150 KB, and a total of exactly 60 MB; one byte more is over', () => {
    const both = { en: manifest({ 'tech-x/job': entry(['tech.one']) }), ar: manifest({ 'tech-x/job': entry(['tech.one']) }) };
    expect(checkShots([g], both, () => ({ bytes: 150 * 1024 }))).toEqual([]);
    expect(checkShots([g], both, () => ({ bytes: 150 * 1024 + 1 }))).toEqual([
      'Picture en/phone/tech-x/job.webp is 151 KB; the limit is 150 KB.',
      'Picture ar/phone/tech-x/job.webp is 151 KB; the limit is 150 KB.',
    ]);
    // 480 pictures of 128 KB are 60 MB exactly.
    const many = manifest(Object.fromEntries(Array.from({ length: 480 }, (_, i) => [`tech-x/s${i}`, { ...entry([]), file: `phone/tech-x/s${i}.webp` }])));
    const total = (extra: number) => checkShots([g], { en: many, ar: manifest({}) }, (_, path) => ({ bytes: 128 * 1024 + (path === 'phone/tech-x/s0.webp' ? extra : 0) }))
      .filter((m) => m.startsWith('Help pictures'));
    expect(total(0)).toEqual([]);
    expect(total(1)).toEqual(['Help pictures total 60.1 MB; the budget is 60 MB.']);
  });
});
