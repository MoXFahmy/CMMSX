import { existsSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterAll, describe, expect, it, vi } from 'vitest';
import type { GuideFile, HelpContent, WhatsNewFile } from '../help/types';
import { helpContent, languageModule, metaModule, readHelpSources, toContent, validateHelp, type HelpSources } from './helpContent';

/** 0.43.0 (test 14): the helpContent() plugin reads and checks the help files and serves one module per language, with picture imports. */
const made: string[] = [];
afterAll(() => { for (const d of made) rmSync(d, { recursive: true, force: true }); });

const write = (dir: string, rel: string, value: unknown) => {
  const file = join(dir, rel);
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file, typeof value === 'string' ? value : JSON.stringify(value, null, 2));
};

const startJob: GuideFile = {
  schema: 1, id: 'tech-start-job', kind: 'task', device: 'phone', module: 'tech', roles: ['technician'], since: '0.43.0',
  routes: ['/tech'], permissions: [], offline: true, doItNow: '/tech',
  title: { en: 'Start a job', ar: 'بدء أمر عمل' },
  summary: { en: 'Open a job and start the clock.', ar: 'افتح أمر العمل وابدأ احتساب الوقت.' },
  keywords: { en: ['start', 'clock'], ar: ['بدء', 'وقت'] },
  steps: [
    { text: { en: 'Open the job from **My jobs**.', ar: 'افتح أمر العمل من قائمة أعمالي.' }, anchor: 'tech.jobs.first', shot: 'list' },
    { text: { en: 'Tap [[tech.startWork]] to start the clock.', ar: 'اضغط [[tech.startWork]] لبدء احتساب الوقت.' }, anchor: 'tech.job.start', shot: 'start', note: 'info' },
    { text: { en: 'The phone keeps the time while you work offline.', ar: 'يحفظ الهاتف الوقت أثناء العمل دون اتصال.' }, shot: null, noShot: 'Nothing changes on the screen here.' },
  ],
  related: [],
  capture: { user: 'technician', start: '/tech', shots: [{ id: 'list', do: [['goto', '/tech']] }, { id: 'start', do: [['click', 'tech.job.start']] }] },
};
const finishJob: GuideFile = {
  ...startJob, id: 'tech-finish-job', offline: undefined, doItNow: undefined,
  title: { en: 'Finish a job', ar: 'إنهاء أمر عمل' },
  summary: { en: 'Close the job when the work is done.', ar: 'أغلق أمر العمل عند انتهاء الأعمال.' },
  keywords: { en: ['finish', 'done'], ar: ['إنهاء', 'انتهاء'] },
  steps: [{ text: { en: 'Tap [[tech.finishJob]] when the work is done.', ar: 'اضغط [[tech.finishJob]] عند انتهاء الأعمال.' }, anchor: 'tech.job.finish', shot: 'finish' }],
  related: ['tech-start-job'],
  capture: { user: 'technician', start: '/tech', shots: [{ id: 'finish', do: [['goto', '/tech']] }] },
};
const modules = [{ key: 'tech', icon: 'IconDeviceMobile', title: { en: 'Technician app', ar: 'تطبيق الفني' }, text: { en: 'Jobs on the phone.', ar: 'الأعمال على الهاتف.' } }];
const whatsNew = (version: string, en: string, ar: string): WhatsNewFile => ({
  version, date: '2026-12-07', items: [{ roles: ['technician'], title: { en, ar }, text: { en: `${en}, explained.`, ar: `${ar}، بالتفصيل.` }, guide: 'tech-start-job' }],
});
/** The help's own words (B1), as in src/help/words/: no `help` level. */
const WORDS_EN = { title: 'Help and guides', hint: { job: 'Open a job first' } };
const WORDS_AR = { title: 'المساعدة والأدلة', hint: { job: 'افتح أمر العمل أولًا' } };
const shot = (file: string) => ({ file, w: 720, h: 1560, scale: 2, boxes: { 'tech.jobs.first': [10, 20, 300, 48] }, raw: 'a'.repeat(64) });

/** A help folder with two guides, both languages and one picture (the en picture of tech-start-job/list). */
function helpFolder(): string {
  const dir = mkdtempSync(join(tmpdir(), 'cmx-help-'));
  made.push(dir);
  write(dir, 'guides/tech/tech-start-job.json', startJob);
  write(dir, 'guides/tech/tech-finish-job.json', finishJob);
  write(dir, 'modules.json', modules);
  write(dir, 'paths.json', { technician: ['tech-start-job', 'tech-finish-job'], engineer: [], storekeeper: [], admin: [] });
  write(dir, 'synonyms.json', [['wo', 'work order', 'أمر عمل']]);
  write(dir, 'allowlist.json', []);
  write(dir, 'whats-new/0.9.1.json', whatsNew('0.9.1', 'Older news', 'أخبار أقدم'));
  write(dir, 'whats-new/0.43.0.json', whatsNew('0.43.0', 'Help on the phone', 'المساعدة على الهاتف'));
  // en: the picture of list exists; start has an entry but no file yet. ar: list has an entry and no file.
  write(dir, 'shots/en.json', { version: '0.43.0', frozenAt: '2026-05-12T07:00:00Z', shots: { 'tech-start-job/list': shot('phone/tech-start-job/list.webp'), 'tech-start-job/start': shot('phone/tech-start-job/start.webp') } });
  write(dir, 'shots/ar.json', { version: '0.43.0', frozenAt: '2026-05-12T07:00:00Z', shots: { 'tech-start-job/list': shot('phone/tech-start-job/list.webp') } });
  write(dir, 'shots/en/phone/tech-start-job/list.webp', 'RIFF-not-really-a-webp');
  write(dir, 'words/en.json', WORDS_EN);
  write(dir, 'words/ar.json', WORDS_AR);
  return dir;
}

const read = (dir: string) => {
  const r = readHelpSources(dir);
  expect(r.problems).toEqual([]);
  return r.sources;
};
const clone = <T,>(v: T): T => structuredClone(v);

/** The module's picture imports, and its default export parsed with each picture as `{ import: <path> }`. */
function parseModule(src: string): { imports: Map<string, string>; content: HelpContent } {
  const imports = new Map([...src.matchAll(/^import (p\d+) from (".*");$/gm)].map((m) => [m[1], JSON.parse(m[2]) as string]));
  const body = src.slice(src.indexOf('export default ') + 'export default '.length).trim().replace(/;$/, '');
  const json = body.replace(/"url":(p\d+)/g, (_, id: string) => `"url":${JSON.stringify({ import: imports.get(id) })}`);
  return { imports, content: JSON.parse(json) as HelpContent };
}
const guideIn = (c: HelpContent, id: string) => c.guides.find((g) => g.id === id)!;

describe('readHelpSources', () => {
  it('reads the guides of every folder, the lists, What\'s new and both manifests', () => {
    const s = read(helpFolder());
    expect(s.guides.map((g) => g.path)).toEqual(['guides/tech/tech-finish-job.json', 'guides/tech/tech-start-job.json']);
    expect(s.guides[1].json.title.en).toBe('Start a job');
    expect(s.modules.map((m) => m.key)).toEqual(['tech']);
    expect(s.paths.technician).toEqual(['tech-start-job', 'tech-finish-job']);
    expect(s.synonyms).toEqual([['wo', 'work order', 'أمر عمل']]);
    expect(s.whatsNew.map((w) => w.name).sort()).toEqual(['0.43.0.json', '0.9.1.json']);
    expect(Object.keys(s.manifests.en.shots)).toEqual(['tech-start-job/list', 'tech-start-job/start']);
    expect(Object.keys(s.manifests.ar.shots)).toEqual(['tech-start-job/list']);
    expect(s.words).toEqual({ en: WORDS_EN, ar: WORDS_AR });
  });

  it('names the file of a JSON error or a file it cannot read', () => {
    const dir = helpFolder();
    write(dir, 'guides/work/broken-guide.json', '{ "id": ');
    rmSync(join(dir, 'modules.json'));
    const { problems, sources } = readHelpSources(dir);
    expect(problems).toHaveLength(2);
    expect(problems[0]).toMatch(/^guides\/work\/broken-guide\.json: is not valid JSON/);
    expect(problems[1]).toMatch(/^modules\.json: cannot be read/);
    expect(sources.guides).toHaveLength(2);
    expect(sources.modules).toEqual([]);
  });

  // Re-run by every guide task: the repository's own help folder reads and validates cleanly (the test-time gate, F22).
  it('reads the repository\'s real help folder with no problem, and it validates', () => {
    const real = readHelpSources(fileURLToPath(new URL('../help', import.meta.url)));
    expect(real.problems).toEqual([]);
    expect(validateHelp(real.sources)).toEqual([]);
  });
});

describe('validateHelp', () => {
  it('passes the two guides and the lists', () => {
    expect(validateHelp(read(helpFolder()))).toEqual([]);
  });

  it('names the file and the field of a guide with no Arabic step text', () => {
    const s = clone(read(helpFolder()));
    s.guides[1].json.steps[0].text.ar = '';
    expect(validateHelp(s)).toEqual(['guides/tech/tech-start-job.json: steps[0].text.ar is empty']);
  });

  it('refuses one id in two folders', () => {
    const s = clone(read(helpFolder()));
    s.guides.push({ path: 'guides/work/tech-start-job.json', json: clone(startJob) });
    expect(validateHelp(s)).toContain("guides/work/tech-start-job.json: id 'tech-start-job' is also used by guides/tech/tech-start-job.json");
  });

  it('runs the checks of every other help file', () => {
    const s = clone(read(helpFolder()));
    s.whatsNew[0].json.date = '2026-02-31';
    s.modules.push(clone(s.modules[0]));
    delete (s.paths as Partial<HelpSources['paths']>).admin;
    s.manifests.ar.frozenAt = '';
    s.synonyms = [['wo', '']];
    const problems = validateHelp(s);
    expect(problems.some((p) => p.startsWith(`whats-new/${s.whatsNew[0].name}: date`))).toBe(true);
    expect(problems).toContain("modules.json: modules[1].key 'tech' is used twice");
    expect(problems).toContain('paths.json: admin is missing');
    expect(problems.some((p) => p.startsWith('shots/ar.json: frozenAt'))).toBe(true);
    expect(problems).toContain('synonyms.json: [0][1] is empty');
  });

  it('checks the two word files: the same keys, and Arabic in the Arabic', () => {
    const s = clone(read(helpFolder()));
    s.words.ar = { title: 'Help and guides' };
    expect(validateHelp(s)).toEqual(['words/ar.json: hint.job is missing', 'words/ar.json: title is mostly English (0 % Arabic letters)']);
  });
});

describe('languageModule and toContent', () => {
  const allText = (g: GuideFile, lang: 'en' | 'ar') => [g.summary[lang], ...g.steps.map((x) => x.text[lang])];

  it('puts only its own language\'s text in each module; the other language\'s title and keywords sit in other', () => {
    const dir = helpFolder();
    const s = read(dir);
    const en = languageModule(s, 'en', join(dir, 'shots'));
    const ar = languageModule(s, 'ar', join(dir, 'shots'));
    for (const g of [startJob, finishJob]) {
      for (const text of allText(g, 'ar')) { expect(en).not.toContain(text); expect(ar).toContain(text); }
      for (const text of allText(g, 'en')) { expect(ar).not.toContain(text); expect(en).toContain(text); }
    }
    for (const w of ['المساعدة على الهاتف', 'الأعمال على الهاتف.']) expect(en).not.toContain(w);
    for (const w of ['Help on the phone', 'Jobs on the phone.']) expect(ar).not.toContain(w);
    // B1: each module carries its own language's help words, and never the other's.
    expect(en).toContain(`export const words = ${JSON.stringify(WORDS_EN)};`);
    expect(ar).toContain(`export const words = ${JSON.stringify(WORDS_AR)};`);
    for (const w of [WORDS_AR.title, WORDS_AR.hint.job]) expect(en).not.toContain(w);
    for (const w of [WORDS_EN.title, WORDS_EN.hint.job]) expect(ar).not.toContain(w);
    const enGuide = guideIn(toContent(s, 'en'), 'tech-start-job');
    expect(enGuide).toMatchObject({ title: 'Start a job', keywords: ['start', 'clock'], other: { title: 'بدء أمر عمل', keywords: ['بدء', 'وقت'] } });
    expect(guideIn(toContent(s, 'ar'), 'tech-start-job')).toMatchObject({ title: 'بدء أمر عمل', other: { title: 'Start a job', keywords: ['start', 'clock'] } });
    expect(toContent(s, 'en').modules).toEqual([{ key: 'tech', icon: 'IconDeviceMobile', title: 'Technician app', text: 'Jobs on the phone.', other: { title: 'تطبيق الفني' } }]);
  });

  it('serializes toContent, with one import per existing picture in place of its url', () => {
    const dir = helpFolder();
    const s = read(dir);
    const { imports, content } = parseModule(languageModule(s, 'en', join(dir, 'shots')));
    expect([...imports.values()]).toEqual([join(dir, 'shots/en/phone/tech-start-job/list.webp')]);
    for (const path of imports.values()) expect(existsSync(path)).toBe(true);
    const steps = guideIn(content, 'tech-start-job').steps;
    expect(steps[0].shot).toEqual({ url: { import: join(dir, 'shots/en/phone/tech-start-job/list.webp') }, w: 720, h: 1560, scale: 2, boxes: { 'tech.jobs.first': [10, 20, 300, 48] } });
    // The rest of the module is exactly toContent, whose urls are all null.
    (steps[0].shot as { url: unknown }).url = null;
    expect(content).toEqual(toContent(s, 'en'));
  });

  it('does not ship a step\'s noShot text: nothing at runtime reads it', () => {
    const s = read(helpFolder());
    expect(s.guides.find((g) => g.json.id === 'tech-start-job')!.json.steps[2].noShot).toBe('Nothing changes on the screen here.');
    for (const lang of ['en', 'ar'] as const) {
      const c = toContent(s, lang);
      for (const g of c.guides) for (const st of g.steps) expect(st).not.toHaveProperty('noShot');
      expect(JSON.stringify(c)).not.toContain('Nothing changes on the screen here.');
    }
    expect(languageModule(s, 'en', 'unused')).not.toContain('noShot');
  });

  it('gives each step of a shared picture only the box of its own anchor, and {} when it has none', () => {
    const s = clone(read(helpFolder()));
    const g = s.guides.find((x) => x.json.id === 'tech-start-job')!.json;
    const text = g.steps[0].text;
    g.steps = [
      { text, anchor: 'tech.a', shot: 'list' }, { text, anchor: 'tech.b', shot: 'list' },
      { text, shot: 'list' }, { text, anchor: 'tech.missing', shot: 'list' },
    ];
    for (const lang of ['en', 'ar'] as const) {
      s.manifests[lang].shots['tech-start-job/list'].boxes = { 'tech.a': [1, 2, 3, 4], 'tech.b': [5, 6, 7, 8], 'tech.c': [9, 9, 9, 9] };
    }
    for (const lang of ['en', 'ar'] as const) {
      const steps = guideIn(toContent(s, lang), 'tech-start-job').steps;
      expect(steps.map((st) => st.shot?.boxes)).toEqual([{ 'tech.a': [1, 2, 3, 4] }, { 'tech.b': [5, 6, 7, 8] }, {}, {}]);
      expect(steps[0].shot).toMatchObject({ w: 720, h: 1560, scale: 2 });
    }
    // The manifest itself is untouched.
    expect(Object.keys(s.manifests.en.shots['tech-start-job/list'].boxes)).toEqual(['tech.a', 'tech.b', 'tech.c']);
  });

  it('gives a picture whose file is missing url null, and a step with no manifest entry or no shot null', () => {
    const dir = helpFolder();
    const s = read(dir);
    const en = parseModule(languageModule(s, 'en', join(dir, 'shots'))).content;
    // The step's anchor (tech.job.start) has no box in this entry, so it gets none; the overlay then shows no frame, as before.
    expect(guideIn(en, 'tech-start-job').steps[1].shot).toEqual({ url: null, w: 720, h: 1560, scale: 2, boxes: {} });
    expect(guideIn(en, 'tech-start-job').steps[2]).toEqual({ text: 'The phone keeps the time while you work offline.', shot: null });
    expect(guideIn(en, 'tech-finish-job').steps[0].shot).toBeNull();
    const ar = languageModule(s, 'ar', join(dir, 'shots'));
    expect(ar).not.toMatch(/^import /m);
    expect(guideIn(parseModule(ar).content, 'tech-start-job').steps[0].shot).toMatchObject({ url: null, w: 720 });
  });

  it('keeps the guide\'s metadata, leaves out its capture, and lists What\'s new newest first', () => {
    const s = read(helpFolder());
    const g = guideIn(toContent(s, 'en'), 'tech-start-job');
    expect(g).toMatchObject({ id: 'tech-start-job', kind: 'task', device: 'phone', module: 'tech', roles: ['technician'], since: '0.43.0', routes: ['/tech'], permissions: [], offline: true, doItNow: '/tech', related: [] });
    expect(g).not.toHaveProperty('capture');
    expect(g).not.toHaveProperty('schema');
    expect(g.steps[1]).toMatchObject({ text: 'Tap [[tech.startWork]] to start the clock.', anchor: 'tech.job.start', note: 'info' });
    const c = toContent(s, 'ar');
    expect(c.lang).toBe('ar');
    expect(c.whatsNew.map((w) => w.version)).toEqual(['0.43.0', '0.9.1']);
    expect(c.whatsNew[0].items[0]).toEqual({ roles: ['technician'], title: 'المساعدة على الهاتف', text: 'المساعدة على الهاتف، بالتفصيل.', guide: 'tech-start-job' });
    expect(c.paths.technician).toEqual(['tech-start-job', 'tech-finish-job']);
    expect(c.synonyms).toEqual([['wo', 'work order', 'أمر عمل']]);
  });
});

describe('metaModule', () => {
  const withVersions = (...versions: string[]): HelpSources => {
    const s = read(helpFolder());
    return { ...s, whatsNew: versions.map((v) => ({ name: `${v}.json`, json: whatsNew(v, 'News', 'أخبار') })) };
  };

  it('exports the newest What\'s new version, compared as numbers', () => {
    expect(metaModule(withVersions('0.9.1', '0.43.0'))).toBe("export const latest = '0.43.0';\n");
    expect(metaModule(withVersions('0.100.0', '0.43.0'))).toBe("export const latest = '0.100.0';\n");
    expect(metaModule(withVersions())).toBe("export const latest = '';\n");
  });
});

describe('helpContent plugin', () => {
  type Ctx = { error: (m: string) => never; warn: (m: string) => void };
  const setup = (dir: string, command: 'build' | 'serve') => {
    const plugin = helpContent({ helpDir: dir });
    (plugin.configResolved as (c: unknown) => void)({ command, root: dirname(dir) });
    const errors: string[] = [];
    const warn = vi.fn();
    const ctx: Ctx = { error: (m) => { errors.push(m); throw new Error(m); }, warn };
    const call = <A extends unknown[]>(hook: unknown, ...args: A) => (hook as (this: Ctx, ...a: A) => unknown).call(ctx, ...args);
    return { plugin, errors, warn, call };
  };
  const bad = () => {
    const dir = helpFolder();
    const g = clone(startJob);
    g.steps[0].text.ar = '';
    write(dir, 'guides/tech/tech-start-job.json', g);
    write(dir, 'paths.json', '{ "technician": [');
    return dir;
  };

  it('resolves the three virtual modules and nothing else', () => {
    const { plugin, call } = setup(helpFolder(), 'build');
    expect(call(plugin.resolveId, 'virtual:cmx-help/en')).toBe('\0virtual:cmx-help/en');
    expect(call(plugin.resolveId, 'virtual:cmx-help/ar')).toBe('\0virtual:cmx-help/ar');
    expect(call(plugin.resolveId, 'virtual:cmx-help/meta')).toBe('\0virtual:cmx-help/meta');
    expect(call(plugin.resolveId, 'virtual:cmx-help/de')).toBeNull();
    expect(call(plugin.resolveId, './help/content')).toBeNull();
  });

  it('loads each language module and the meta module', () => {
    const dir = helpFolder();
    const { plugin, call } = setup(dir, 'build');
    const s = read(dir);
    expect(call(plugin.load, '\0virtual:cmx-help/en')).toBe(languageModule(s, 'en', join(dir, 'shots')));
    expect(call(plugin.load, '\0virtual:cmx-help/ar')).toBe(languageModule(s, 'ar', join(dir, 'shots')));
    expect(call(plugin.load, '\0virtual:cmx-help/meta')).toBe("export const latest = '0.43.0';\n");
    expect(call(plugin.load, '/src/App.tsx')).toBeNull();
  });

  it('fails the build with every problem, one per line', () => {
    const { plugin, errors, warn, call } = setup(bad(), 'build');
    expect(() => call(plugin.buildStart)).toThrow();
    expect(errors).toHaveLength(1);
    const lines = errors[0].split('\n');
    expect(lines).toContain('guides/tech/tech-start-job.json: steps[0].text.ar is empty');
    expect(lines.some((l) => /^paths\.json: is not valid JSON/.test(l))).toBe(true);
    expect(warn).not.toHaveBeenCalled();
  });

  it('only warns in the dev server and in Vitest, so an unfinished guide breaks neither (F22)', () => {
    const { plugin, errors, warn, call } = setup(bad(), 'serve');
    call(plugin.buildStart);
    expect(errors).toEqual([]);
    expect(warn).toHaveBeenCalledTimes(1);
    expect(String(warn.mock.calls[0][0])).toContain('guides/tech/tech-start-job.json: steps[0].text.ar is empty');
  });

  it('says nothing when the help files are valid', () => {
    const { plugin, errors, warn, call } = setup(helpFolder(), 'build');
    call(plugin.buildStart);
    expect(errors).toEqual([]);
    expect(warn).not.toHaveBeenCalled();
  });
});
