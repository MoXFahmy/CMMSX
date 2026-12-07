import type { i18n as I18n } from 'i18next';
import { ARABIC_MIN_SHARE, arabicShare } from './arabic';
import type { Lang } from './types';

/**
 * The help's own words (B1): the `help.*` labels that only help code shows, in src/help/words/<lang>.json, without the `help` level. They
 * travel in that language's help module (virtual:cmx-help/en|ar), so the first page carries only the shell's few words (src/locales).
 */
export type HelpWords = { [key: string]: string | HelpWords };

/** key path → text, for every string under `tree` (a value that is neither a string nor an object is left out; validateWords names it). */
export function flattenWords(tree: HelpWords, prefix = ''): Map<string, string> {
  const out = new Map<string, string>();
  for (const [k, v] of Object.entries(tree)) {
    if (typeof v === 'string') out.set(prefix + k, v);
    else if (v && typeof v === 'object' && !Array.isArray(v)) for (const [kk, vv] of flattenWords(v, `${prefix}${k}.`)) out.set(kk, vv);
  }
  return out;
}

const isTree = (v: unknown): v is HelpWords => !!v && typeof v === 'object' && !Array.isArray(v);
const names = (s: string) => [...s.matchAll(/\{\{(\w+)\}\}/g)].map((m) => m[1]).sort().join(',');

/** The values that are neither text nor a group, and the empty texts, of one file. */
function shapeProblems(tree: HelpWords, file: string, prefix = ''): string[] {
  return Object.entries(tree).flatMap(([k, v]) => {
    if (typeof v === 'string') return v.trim() === '' ? [`${file}: ${prefix}${k} is empty`] : [];
    if (isTree(v)) return shapeProblems(v, file, `${prefix}${k}.`);
    return [`${file}: ${prefix}${k} is not text`];
  });
}

/**
 * The problems with the two word files: each an object of texts; the same keys and the same `{{names}}` in both; the Arabic at least 70 %
 * Arabic letters after the kept-Latin words (D7). The English may name Arabic itself ("Read in العربية"), so it has no script rule.
 */
export function validateWords(words: Record<Lang, unknown>): string[] {
  const problems: string[] = [];
  const trees: Partial<Record<Lang, HelpWords>> = {};
  for (const lang of ['en', 'ar'] as const) {
    const file = `words/${lang}.json`;
    const tree = words[lang];
    if (!isTree(tree)) { problems.push(`${file}: is not an object of texts`); continue; }
    trees[lang] = tree;
    problems.push(...shapeProblems(tree, file));
  }
  if (!trees.en || !trees.ar) return problems;
  const en = flattenWords(trees.en), ar = flattenWords(trees.ar);
  for (const k of en.keys()) if (!ar.has(k)) problems.push(`words/ar.json: ${k} is missing`);
  for (const k of ar.keys()) if (!en.has(k)) problems.push(`words/en.json: ${k} is missing`);
  for (const [k, text] of en) {
    const other = ar.get(k);
    if (other !== undefined && names(text) !== names(other)) problems.push(`words/ar.json: ${k} has other {{values}} than the English`);
  }
  for (const [k, text] of ar) {
    const share = arabicShare(text);
    if (share !== null && share < ARABIC_MIN_SHARE) problems.push(`words/ar.json: ${k} is mostly English (${Math.round(share * 100)} % Arabic letters)`);
  }
  return problems;
}

/**
 * Adds one language's help words under `help`, deep-merged into the app's translations without overwriting a key that is already there
 * (the shell's own help words in src/locales). The help loader calls it before any help page or the drawer shows the content.
 */
export function registerHelpWords(i18n: Pick<I18n, 'addResourceBundle'>, lang: Lang, words: HelpWords): void {
  i18n.addResourceBundle(lang, 'translation', { help: words }, true, false);
}
