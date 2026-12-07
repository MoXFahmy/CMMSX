import type { Guide, HelpContent } from './types';
import { labelKeys, plainHelpText, type TFn } from './text';

/** The spec's Normalization, in its order: NFKC and lower case; strip Arabic marks and tatweel; fold letters and digits; strip accents; punctuation to space. */
export const normalize = (s: string): string => s.normalize('NFKC').toLowerCase()
  .replace(/[ً-ٰٟۖ-ۭـ]/g, '')
  .replace(/[أإآٱ]/g, 'ا').replace(/ة/g, 'ه').replace(/ى/g, 'ي')
  .replace(/ؤ/g, 'و').replace(/ئ/g, 'ي')
  .replace(/[٠-٩]/g, (c) => String(c.charCodeAt(0) - 0x660))
  .replace(/[۰-۹]/g, (c) => String(c.charCodeAt(0) - 0x6F0))
  .normalize('NFD').replace(/[̀-ͯ]/g, '')
  .replace(/[^\p{L}\p{N}\p{M}\s]+/gu, ' ').replace(/\s+/g, ' ').trim();

const ARABIC = /[؀-ۿ]/;
const AR_PREFIXES = ['بال', 'كال', 'فال', 'وال', 'لل', 'ال'];
const AR_SUFFIXES = ['ات', 'ون', 'ين'];

const stemArabic = (word: string): string => {
  let w = word;
  if (w.length >= 4 && w[0] === 'و') w = w.slice(1);
  const prefix = AR_PREFIXES.find((p) => w.startsWith(p) && w.length - p.length >= 3);
  if (prefix) w = w.slice(prefix.length);
  const suffix = AR_SUFFIXES.find((x) => w.length >= 5 && w.endsWith(x));
  return suffix ? w.slice(0, -suffix.length) : w;
};

const stemEnglish = (w: string): string => {
  if (w.endsWith('ies')) return `${w.slice(0, -3)}y`;
  if (/(s|x|ch|sh)es$/.test(w)) return w.slice(0, -2);
  if (w.length >= 4 && w.endsWith('s') && !w.endsWith('ss')) return w.slice(0, -1);
  return w;
};

/** Light stemming, by script per word: Arabic rules for Arabic letters, English rules otherwise. */
export const stem = (word: string): string => (ARABIC.test(word) ? stemArabic(word) : stemEnglish(word));

/** Normalized, split on spaces, stemmed. */
export const words = (s: string): string[] => normalize(s).split(' ').filter(Boolean).map(stem);

/** True when the words are one edit apart (substitution, insertion, deletion or neighbour swap) and both have 5+ characters. */
export const damerau1 = (a: string, b: string): boolean => {
  if (a.length < 5 || b.length < 5 || a === b || Math.abs(a.length - b.length) > 1) return false;
  let i = 0;
  while (a[i] === b[i]) i++;
  if (a.length === b.length) {
    return a.slice(i + 1) === b.slice(i + 1) || (a[i] === b[i + 1] && a[i + 1] === b[i] && a.slice(i + 2) === b.slice(i + 2));
  }
  const [long, short] = a.length > b.length ? [a, b] : [b, a];
  return long.slice(i + 1) === short.slice(i);
};

type Kind = 'title' | 'keywords' | 'labels' | 'other' | 'summary' | 'step';
type Field = { kind: Kind; w: number; text: string; toks: string[]; set: Set<string> };
type Entry = { id: string; title: string; fields: Field[] };
export type HelpIndex = { entries: Entry[]; syn: Map<string, string[][]>; longest: number };
export type Hit = { id: string; score: number; snippet: { text: string; match: boolean }[] };

const field = (kind: Kind, w: number, text: string): Field => {
  const toks = words(text);
  return { kind, w, text, toks: [...new Set(toks)], set: new Set(toks) };
};

const entryOf = (g: Guide, t: TFn): Entry => {
  const texts = [g.summary, ...g.steps.map((s) => s.text)];
  const labels = [...new Set(texts.flatMap(labelKeys))].map(t).join(' ');
  // Title and keywords hold no markup (the format forbids it), so only summary and steps go through plainHelpText.
  const fields = [
    field('title', 6, g.title), field('keywords', 4, g.keywords.join(', ')), field('labels', 3, labels),
    field('other', 3, g.other.title), field('other', 2, g.other.keywords.join(', ')),
    field('summary', 2, plainHelpText(g.summary, t)), ...g.steps.map((s) => field('step', 1, plainHelpText(s.text, t))),
  ];
  return { id: g.id, title: g.title, fields: fields.filter((f) => f.toks.length > 0) };
};

/** Built once when help opens: weighted fields per guide (title 6, keywords 4, labels 3, summary 2, steps 1; the other language's title and keywords at half) and the synonym groups. */
export const buildIndex = (content: HelpContent, t: TFn): HelpIndex => {
  const syn = new Map<string, string[][]>();
  let longest = 1;
  for (const group of content.synonyms) {
    const members = group.map(words).filter((m) => m.length > 0);
    for (const m of members) {
      longest = Math.max(longest, m.length);
      const key = m.join(' ');
      const seen = new Set((syn.get(key) ?? []).map((o) => o.join(' ')));
      const others = members.filter((o) => o.join(' ') !== key && !seen.has(o.join(' ')) && seen.add(o.join(' ')));
      syn.set(key, [...(syn.get(key) ?? []), ...others]);
    }
  }
  return { entries: content.guides.map((g) => entryOf(g, t)), syn, longest };
};

type Alt = { toks: string[]; m: number };
type Unit = { alts: Alt[]; word?: string; last: boolean };

/** A query word, or a phrase that is a synonym member, with the words it can also be matched by. */
const unitsOf = (q: string[], index: HelpIndex): Unit[] => {
  const units: Unit[] = [];
  for (let i = 0; i < q.length;) {
    let len = Math.min(index.longest, q.length - i);
    while (len > 1 && !index.syn.has(q.slice(i, i + len).join(' '))) len--;
    const toks = q.slice(i, i + len);
    const syns = index.syn.get(toks.join(' ')) ?? [];
    units.push({ alts: [{ toks, m: 1 }, ...syns.map((s) => ({ toks: s, m: 0.8 }))], word: len === 1 ? q[i] : undefined, last: i + len === q.length });
    i += len;
  }
  return units;
};

/** The best match of one unit in one field: exact x1, synonym x0.8, prefix on the last word x0.7, one typo x0.6, times the field's weight. */
const matchField = (f: Field, u: Unit): { s: number; toks: string[] } => {
  let s = 0;
  let toks: string[] = [];
  for (const a of u.alts) {
    if (f.w * a.m > s && a.toks.every((x) => f.set.has(x))) { s = f.w * a.m; toks = a.toks; }
  }
  const w = u.word;
  if (w && u.last && w.length >= 2 && f.w * 0.7 > s) {
    const hits = f.toks.filter((x) => x.length > w.length && x.startsWith(w));
    if (hits.length) { s = f.w * 0.7; toks = hits; }
  }
  if (w && f.w * 0.6 > s) {
    const hits = f.toks.filter((x) => damerau1(w, x));
    if (hits.length) { s = f.w * 0.6; toks = hits; }
  }
  return { s, toks };
};

/** The field's plain text with the matched words marked. */
const snippetOf = (text: string, marks: Set<string>): Hit['snippet'] => {
  const parts = text.split(/(\s+)/).filter((p) => p !== '').map((p) => ({ text: p, match: /\S/.test(p) && words(p).some((x) => marks.has(x)) }));
  const out: Hit['snippet'] = [];
  parts.forEach((p, i) => {
    const bridge = !/\S/.test(p.text) && parts[i - 1]?.match && parts[i + 1]?.match;
    const match = p.match || !!bridge;
    const last = out[out.length - 1];
    if (last && last.match === match) last.text += p.text;
    else out.push({ text: p.text, match });
  });
  return out;
};

const cmp = (a: string, b: string): number => (a < b ? -1 : a > b ? 1 : 0);
/** Score, then normalized title by code unit (the same in every browser and locale), then id. */
const byScoreThenTitle = (titles: Map<string, string>) => (a: Hit, b: Hit): number => b.score - a.score
  || cmp(titles.get(a.id) ?? '', titles.get(b.id) ?? '') || cmp(a.id, b.id);

/** Guides where every query word matches (`full`) or, only when there are none, where at least one does (`partial`). */
export const searchHelp = (index: HelpIndex, query: string, limit = 20): { full: Hit[]; partial: Hit[] } => {
  const units = unitsOf(words(query), index);
  if (units.length === 0) return { full: [], partial: [] };
  const full: Hit[] = [];
  const partial: Hit[] = [];
  const titles = new Map<string, string>();
  for (const e of index.entries) {
    const perField = e.fields.map(() => ({ s: 0, marks: new Set<string>() }));
    let score = 0;
    let matched = 0;
    for (const u of units) {
      let best = 0;
      e.fields.forEach((f, i) => {
        const r = matchField(f, u);
        if (r.s === 0) return;
        perField[i].s += r.s;
        r.toks.forEach((x) => perField[i].marks.add(x));
        best = Math.max(best, r.s);
      });
      score += best;
      if (best > 0) matched++;
    }
    if (matched === 0) continue;
    // The snippet shows the guide's own text: never the label tokens or the other language's fields.
    let top = -1;
    perField.forEach((p, i) => { if (!['labels', 'other'].includes(e.fields[i].kind) && p.s > 0 && (top < 0 || p.s > perField[top].s)) top = i; });
    if (top < 0) top = Math.max(0, e.fields.findIndex((f) => f.kind === 'summary'));
    titles.set(e.id, normalize(e.title));
    (matched === units.length ? full : partial).push({ id: e.id, score, snippet: snippetOf(e.fields[top].text, perField[top].marks) });
  }
  const sort = byScoreThenTitle(titles);
  return { full: full.sort(sort).slice(0, limit), partial: full.length ? [] : partial.sort(sort).slice(0, limit) };
};

/** `searchHelp` wrapped in the performance marks the capture's speed probe reads (D35). */
export const timedSearch = (index: HelpIndex, query: string): ReturnType<typeof searchHelp> => {
  performance.mark('help-search:start');
  const result = searchHelp(index, query);
  performance.measure('help-search', 'help-search:start');
  return result;
};
