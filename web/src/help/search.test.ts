import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import arLocale from '@/locales/ar.json';
import enLocale from '@/locales/en.json';
import { readHelpSources, toContent } from '../build/helpContent';
import synonyms from './synonyms.json';
import { buildIndex, damerau1, normalize, searchHelp, stem, timedSearch, words, type HelpIndex } from './search';
import type { Guide, HelpContent, Lang } from './types';

const labels: Record<string, string> = { 'wo.new': 'New work order', 'store.issue': 'Issue part' };
const t = (k: string): string => labels[k] ?? k;

type Spec = { id: string; title: string; summary?: string; keywords?: string[]; steps?: string[]; other?: { title: string; keywords?: string[] } };
const guide = (s: Spec): Guide => ({
  id: s.id, kind: 'task', device: 'desktop', module: 'work', roles: ['engineer'], since: '0.43.0', routes: [], permissions: [],
  title: s.title, summary: s.summary ?? 'A short summary.', keywords: s.keywords ?? [],
  other: { title: s.other?.title ?? '', keywords: s.other?.keywords ?? [] },
  steps: (s.steps ?? ['Open the page.']).map((text) => ({ text, shot: null })), related: [],
});
const content = (lang: Lang, specs: Spec[]): HelpContent => ({
  lang, guides: specs.map(guide), modules: [], paths: { technician: [], engineer: [], storekeeper: [], admin: [] }, synonyms: synonyms as string[][], whatsNew: [],
});
const ids = (hits: { id: string }[]) => hits.map((h) => h.id);

const EN: Spec[] = [
  { id: 'work-order-create', title: 'Create a work order', summary: 'Raise a job for a broken pump.', steps: ['Tap [[wo.new]].'] },
  { id: 'pm-schedule', title: 'Schedule preventive maintenance', summary: 'Plan routine tasks.' },
  { id: 'lock-out-asset', title: 'Lock out an asset', summary: 'Isolate energy before work starts.' },
  { id: 'store-issue-part', title: 'Issue a part from the store', steps: ['Open the list.', 'Read the meter first.'] },
  { id: 'meter-reading', title: 'Record a meter reading', summary: 'Keep the maintenance history right.' },
  { id: 'permit-request', title: 'Request a work permit', summary: 'Ask for approval to start.' },
  { id: 'pump-overhaul', title: 'Pump overhaul', summary: 'Strip and rebuild.', steps: ['Isolate the valve.'] },
  { id: 'seal-fit', title: 'Fit a shaft seal', steps: ['Order a new kit.', 'Check the gasket.'] },
];
const AR: Spec[] = [
  { id: 'wo-ar', title: 'أمر عمل', other: { title: 'Work order' } },
  { id: 'pm-ar', title: 'الصيانة الوقائية', other: { title: 'Preventive maintenance' } },
  { id: 'store-ar', title: 'صرف قطعة من المخزن' },
  { id: 'lockout-ar', title: 'عزل وقفل المعدة' },
  { id: 'permit-ar', title: 'تصريح عمل' },
  { id: 'pump-ar', title: 'إصلاح المضخة', other: { title: 'Pump overhaul', keywords: ['bearing'] } },
];
const en = buildIndex(content('en', EN), t);
const ar = buildIndex(content('ar', AR), t);
const find = (index: HelpIndex, q: string) => ids(searchHelp(index, q).full);

describe('help search: normalization (test 7)', () => {
  it('folds hamza, marks, tatweel, ta marbuta, digits and accents', () => {
    expect(normalize('أوامر العمل')).toBe(normalize('اوامر العمل'));
    expect(normalize('أوامرُ العمــل')).toBe('اوامر العمل');
    expect(normalize('صيانة')).toBe(normalize('صيانه'));
    expect(normalize('٣')).toBe('3');
    expect(normalize('۳')).toBe('3');
    expect(normalize('Café')).toBe('cafe');
    expect(normalize('ىؤئ')).toBe('يوي');
    expect(words('work-order')).toEqual(['work', 'order']);
  });
});

describe('help search: stemming (test 8)', () => {
  it('stems by script', () => {
    expect(stem('boxes')).toBe('box');
    expect(stem('batteries')).toBe('battery');
    expect(stem('orders')).toBe('order');
    expect(stem('class')).toBe('class');
    expect(stem('gas')).toBe('gas');
    expect(words('والصيانة')).toEqual(['صيانه']);
    expect(words('بالمخزن')).toEqual(['مخزن']);
    expect(stem('الله')).toBe('الله');
    expect(stem('مهندسون')).toBe('مهندس');
    expect(stem('\u0643\u0627\u0644\u0645\u062E\u0632\u0646')).toBe('\u0645\u062E\u0632\u0646');
    expect(stem('\u0641\u0627\u0644\u0645\u062E\u0632\u0646')).toBe('\u0645\u062E\u0632\u0646');
    expect(stem('\u0644\u0644\u0635\u064A\u0627\u0646\u0647')).toBe('\u0635\u064A\u0627\u0646\u0647');
    expect(stem('\u0645\u0647\u0646\u062F\u0633\u064A\u0646')).toBe('\u0645\u0647\u0646\u062F\u0633');
    expect(stem('\u0639\u062F\u0627\u062F\u0627\u062A')).toBe('\u0639\u062F\u0627\u062F');
    expect(stem('\u0642\u0637\u0639')).toBe('\u0642\u0637\u0639');
    expect(stem('watches')).toBe('watch');
    expect(stem('wishes')).toBe('wish');
  });
  it('finds across forms', () => {
    expect(find(ar, 'والصيانة')).toEqual(['pm-ar']);
    expect(find(ar, 'بالمخزن')).toEqual(['store-ar']);
    expect(find(en, 'orders')).toContain('work-order-create');
    expect(find(en, 'seals')).toEqual(['seal-fit']);
  });
});

describe('help search: synonyms (test 9)', () => {
  it('WO finds work order guides in both languages', () => {
    expect(find(en, 'WO')[0]).toBe('work-order-create');
    expect(find(en, 'WO')).toHaveLength(3); // 'wo' is also a prefix of 'work' (last word, x0.7)
    expect(find(ar, 'WO')).toEqual(['wo-ar']);
  });
  it('loto finds lock-out guides', () => {
    expect(find(en, 'loto')).toEqual(['lock-out-asset']);
    expect(find(ar, 'loto')).toEqual(['lockout-ar']);
  });
  it('a phrase member matches as a phrase', () => {
    expect(find(ar, 'امر شغل')).toEqual(['wo-ar']);
    expect(find(ar, 'أمر شغل')).toEqual(['wo-ar']);
  });
  it('PTW finds permit guides', () => {
    expect(find(en, 'PTW')).toEqual(['permit-request']);
    expect(find(ar, 'PTW')).toEqual(['permit-ar']);
  });
  it('scores a synonym at 0.8 of the exact match', () => {
    const exact = searchHelp(en, 'lock out').full[0].score;
    const viaSynonym = searchHelp(en, 'loto').full[0].score;
    expect(viaSynonym).toBeCloseTo(exact * 0.8);
  });
});

describe('help search: Arabic plural work orders', () => {
  const plural = buildIndex(content('ar', [
    { id: 'wo-singular', title: 'أمر العمل' },
    { id: 'other-guide', title: 'تصريح دخول' },
  ]), t);
  it('"اوامر العمل" returns the work-order guide first, as a full match', () => {
    const r = searchHelp(plural, 'اوامر العمل');
    expect(ids(r.full)).toEqual(['wo-singular']);
    expect(r.partial).toEqual([]);
  });
  it('hamza, marks and tatweel give the same first result', () => {
    const first = (q: string) => searchHelp(plural, q).full[0]?.id;
    expect(first('أوامر العمل')).toBe('wo-singular');
    expect(first('أوامرُ العمــل')).toBe('wo-singular');
  });
  it('"أوامر شراء" finds a purchase order guide', () => {
    const po = buildIndex(content('ar', [{ id: 'po-ar', title: 'أمر شراء' }, { id: 'x', title: 'تصريح' }]), t);
    expect(ids(searchHelp(po, 'أوامر شراء').full)).toEqual(['po-ar']);
  });
});

describe('help search: prefix and typos (test 10)', () => {
  it('a one-letter typo of a 5+ letter word matches at 0.6', () => {
    expect(find(en, 'maintenence')).toEqual(expect.arrayContaining(['pm-schedule', 'meter-reading']));
    expect(searchHelp(en, 'overhual').full[0]).toMatchObject({ id: 'pump-overhaul', score: 6 * 0.6 });
  });
  it('a 4-letter word gets no typo match', () => {
    expect(searchHelp(en, 'pmpt')).toEqual({ full: [], partial: [] });
    expect(searchHelp(en, 'pmup')).toEqual({ full: [], partial: [] });
  });
  it('damerau1 needs one edit and 5+ letters on both sides', () => {
    expect(damerau1('valve', 'vavle')).toBe(true);
    expect(damerau1('valve', 'valv')).toBe(false);
    expect(damerau1('valves', 'valve')).toBe(true);
    expect(damerau1('valve', 'vlave')).toBe(true);
    expect(damerau1('valve', 'vilve')).toBe(true);
    expect(damerau1('valve', 'valve')).toBe(false);
    expect(damerau1('valve', 'vxlvx')).toBe(false);
    expect(damerau1('pump', 'pumps')).toBe(false);
  });
  it('prefix works on the last word only, from 2 characters, at 0.7', () => {
    expect(find(en, 'schedule maint')).toEqual(['pm-schedule']);
    const early = searchHelp(en, 'maint schedule');
    expect(early.full).toEqual([]);
    expect(ids(early.partial)).toContain('pm-schedule');
    expect(find(en, 'ove')).toEqual(['pump-overhaul']);
    expect(searchHelp(en, 'pu').full[0].score).toBeCloseTo(6 * 0.7);
    expect(searchHelp(en, 'p').full).toEqual([]);
  });
});

describe('help search: fix round 1', () => {
  const idx = buildIndex(content('en', [
    { id: 'tpl', title: 'Start a job', summary: '**Tap** [[tech.startWork]] to begin.', steps: ['Open the list.'] },
  ]), (k) => (k === 'tech.startWork' ? 'Start work' : k));
  const flat = (q: string) => searchHelp(idx, q).full[0].snippet.map((s) => s.text).join('');
  it('the summary snippet shows resolved labels and no markup', () => {
    const text = flat('begin');
    expect(text).toBe('Tap Start work to begin.');
    for (const raw of ['[[', ']]', '**']) expect(text).not.toContain(raw);
    expect(searchHelp(idx, 'techstartwork').full).toEqual([]);
    expect(searchHelp(idx, 'tech').full).toEqual([]);
  });
  it('the snippet never comes from the labels or the other language', () => {
    const only = buildIndex(content('ar', [{ id: 'g', title: 'عنوان', summary: 'ملخص هنا', other: { title: 'Pump overhaul' }, steps: ['[[store.issue]]'] }]), t);
    const hit = searchHelp(only, 'overhaul').full[0];
    expect(hit.snippet).toEqual([{ text: 'ملخص هنا', match: false }]);
    expect(searchHelp(only, 'issue').full[0].snippet).toEqual([{ text: 'Issue', match: true }, { text: ' part', match: false }]);
    expect(searchHelp(en, 'new').full.find((h) => h.id === 'work-order-create')?.snippet.some((s) => s.text.includes('[['))).toBe(false);
  });
  it('a synonym group whose members stem alike adds one alternate', () => {
    const one = buildIndex({ ...content('en', []), synonyms: [['store', 'stores', 'warehouse']] }, t);
    expect(one.syn.get('store')).toEqual([['warehouse']]);
  });
  it('ties on score break by normalized title, then id, the same everywhere', () => {
    const tie = buildIndex(content('en', [
      { id: 'b', title: 'Pump Zeta' }, { id: 'a', title: 'Pump alpha' }, { id: 'c', title: 'Pump Éta' },
    ]), t);
    expect(ids(searchHelp(tie, 'pump').full)).toEqual(['a', 'c', 'b']);
  });
});

describe('help search: ranking and results (test 11)', () => {
  it('a title hit ranks above a step-text hit', () => {
    const hits = searchHelp(en, 'meter').full;
    expect(ids(hits).slice(0, 2)).toEqual(['meter-reading', 'store-issue-part']);
    expect(hits[0].score).toBeGreaterThan(hits[1].score);
  });
  it('resolves labels and weighs them at 3', () => {
    const hit = searchHelp(en, 'new').full.find((h) => h.id === 'work-order-create');
    expect(hit?.score).toBe(3);
  });
  it('words that no single guide holds together give partial matches only', () => {
    const r = searchHelp(en, 'pump seal');
    expect(r.full).toEqual([]);
    expect(ids(r.partial)).toEqual(expect.arrayContaining(['pump-overhaul', 'seal-fit']));
  });
  it('a full match leaves partial empty', () => {
    const r = searchHelp(en, 'pump overhaul');
    expect(ids(r.full)).toEqual(['pump-overhaul']);
    expect(r.partial).toEqual([]);
  });
  it('an empty query finds nothing', () => {
    expect(searchHelp(en, '  ')).toEqual({ full: [], partial: [] });
  });
  it('returns at most 20 hits, ties by title', () => {
    const specs = Array.from({ length: 30 }, (_, i) => ({ id: `pump-${i}`, title: `Pump ${String.fromCharCode(122 - (i % 26))}${i}` }));
    const EN_TITLE = (id: string) => specs.find((x) => x.id === id)?.title ?? '';
    const many = buildIndex(content('en', specs), t);
    const r = searchHelp(many, 'pump');
    expect(r.full).toHaveLength(20);
    const titles = r.full.map((h) => EN_TITLE(h.id));
    const smallest = specs.map((x) => x.title.toLowerCase()).sort().slice(0, 20);
    expect(titles.map((x) => x.toLowerCase())).toEqual(smallest);
    expect(searchHelp(many, 'pump', 5).full).toHaveLength(5);
  });
  it('marks the matched words in the best field', () => {
    const hit = searchHelp(en, 'overhaul').full[0];
    expect(hit.snippet).toEqual([{ text: 'Pump ', match: false }, { text: 'overhaul', match: true }]);
    const step = searchHelp(en, 'gasket').full[0];
    expect(step.snippet.map((s) => s.text).join('')).toBe('Check the gasket.');
    expect(step.snippet.filter((s) => s.match).map((s) => s.text)).toEqual(['gasket.']);
  });
});

describe('help search: the other language (C8)', () => {
  it('an Arabic index finds an English title word at half weight', () => {
    const hit = searchHelp(ar, 'overhaul').full[0];
    expect(hit).toMatchObject({ id: 'pump-ar', score: 3 });
    expect(searchHelp(ar, 'bearing').full[0].score).toBe(2);
  });
  it('an English index finds an Arabic title word through the synonyms', () => {
    expect(find(en, 'أمر عمل')).toEqual(['work-order-create']);
  });
});

describe('help search: speed (test 12)', () => {
  const vocabulary = ['pump', 'valve', 'motor', 'seal', 'filter', 'oil', 'belt', 'meter', 'permit', 'stock', 'order', 'asset', 'crew', 'cost', 'photo', 'scan'];
  const big = buildIndex(content('en', Array.from({ length: 160 }, (_, i) => ({
    id: `guide-${i}`,
    title: `${vocabulary[i % 16]} ${vocabulary[(i * 7) % 16]} guide ${i}`,
    summary: `How to handle the ${vocabulary[(i * 3) % 16]} in the ${vocabulary[(i * 5) % 16]} routine.`,
    keywords: [vocabulary[(i * 11) % 16], vocabulary[(i * 13) % 16], 'maintenance'],
    steps: Array.from({ length: 6 }, (_, k) => `Step ${k}: check the ${vocabulary[(i + k) % 16]} and the ${vocabulary[(i * k) % 16]}, then confirm.`),
    other: { title: 'العنوان', keywords: ['كلمة'] },
  }))), t);
  it('200 queries over 160 guides take under a second', () => {
    const queries = ['pump', 'wo', 'maintenence valve', 'pum', 'work order', 'stock oil', 'loto', 'فحص', 'purchase order belt', 'asset cost'];
    const start = performance.now();
    let total = 0;
    for (let i = 0; i < 200; i++) { const r = searchHelp(big, queries[i % queries.length]); total += r.full.length + r.partial.length; }
    expect(performance.now() - start).toBeLessThan(1000);
    expect(total).toBeGreaterThan(0);
  });
  it('timedSearch leaves a help-search measure', () => {
    expect(timedSearch(big, 'pump').full.length).toBeGreaterThan(0);
    expect(performance.getEntriesByName('help-search', 'measure').length).toBeGreaterThan(0);
  });

  // Task 15: the same budget over the repository's own guides (all 49 of Help 1 and more), each language with its labels resolved.
  const { sources } = readHelpSources(fileURLToPath(new URL('.', import.meta.url)));
  const labelsOf = (tree: Record<string, unknown>) => (k: string): string => {
    const v = k.split('.').reduce<unknown>((at, part) => (at !== null && typeof at === 'object' ? (at as Record<string, unknown>)[part] : undefined), tree);
    return typeof v === 'string' ? v : k;
  };
  const REAL: Record<Lang, { locale: Record<string, unknown>; queries: string[] }> = {
    en: { locale: enLocale, queries: ['lock', 'permit', 'start a job', 'loto', 'wo', 'tool', 'crew hours', 'qualification', 'map', 'gps position', 'offline', 'meter readng'] },
    ar: { locale: arLocale, queries: ['قفل', 'تصريح', 'ابدأ العمل', 'أداة', 'ساعات الطاقم', 'مؤهلات', 'الخريطة', 'موقع', 'اوفلاين', 'أمر عمل', 'loto', 'عداد'] },
  };
  it.each(['en', 'ar'] as const)('200 queries over the repository\'s guides in %s take under a second', (lang) => {
    const content = toContent(sources, lang);
    expect(content.guides.length).toBeGreaterThanOrEqual(49);
    const index = buildIndex(content, labelsOf(REAL[lang].locale));
    const { queries } = REAL[lang];
    const start = performance.now();
    let total = 0;
    for (let i = 0; i < 200; i++) { const r = searchHelp(index, queries[i % queries.length]); total += r.full.length + r.partial.length; }
    expect(performance.now() - start).toBeLessThan(1000);
    expect(total).toBeGreaterThan(0);
  });
});

describe('synonyms.json', () => {
  it('holds 50 groups of non-empty members (30 of Help 1, 20 of Help 2)', () => {
    expect(synonyms).toHaveLength(50);
    for (const group of synonyms) {
      expect(group.length).toBeGreaterThanOrEqual(2);
      for (const m of group) expect(typeof m === 'string' && m.trim() !== '').toBe(true);
    }
  });
});

describe('synonyms.json: no overlap (Task 19, E17)', () => {
  it('puts no synonym member in two groups', () => {
    const owner = new Map<string, number>();
    const clashes: string[] = [];
    (synonyms as string[][]).forEach((group, i) => {
      for (const m of group) {
        const key = words(m).join(' ');
        const other = owner.get(key);
        if (other !== undefined && other !== i) clashes.push(`"${m}" (group ${i}) is "${key}" in group ${other}`);
        else owner.set(key, i);
      }
    });
    expect(clashes).toEqual([]);
  });
});
