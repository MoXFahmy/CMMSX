import { MantineProvider } from '@mantine/core';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createInstance } from 'i18next';
import { createElement, type ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter } from 'react-router';
import { afterAll, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import enWords from './words/en.json';
import arWords from './words/ar.json';
import { HelpDrawerView } from './HelpDrawer';
import HelpPages from './HelpPages';
import { registerHelpWords } from './registerWords';
import TechHelpPages from './tech/TechHelpPages';
import { TechHelpSheetView } from './tech/TechHelpSheet';
import { flattenWords, validateWords, type HelpWords } from './words';

/**
 * B1 (controller ruling on Task 4): the first page carries only the help words the first page shows. A `help.*` key is in src/locales only
 * when first-load code uses it (src/help/shell/ and every file outside src/help/); every other help word is in src/help/words/<lang>.json,
 * which travels in that language's help module.
 */
const sources = Object.entries(
  import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx'], { query: '?raw', import: 'default', eager: true }),
) as [string, string][];
const isTest = (path: string) => /\.test\.tsx?$/.test(path) || path.startsWith('/src/test/');
/** Lazy help code: src/help/ but the shell. The build plugins (src/build/) render nothing. */
const isLazyHelp = (path: string) => path.startsWith('/src/help/') && !path.startsWith('/src/help/shell/');
const isFirstLoad = (path: string) => !isTest(path) && !isLazyHelp(path) && !path.startsWith('/src/build/');

/** The literal `help.*` keys a file names: t('help.x'), i18nKey="help.x", message="help.x"…; a `data-help` anchor is not a key. */
const helpKeysOf = (text: string) => [...text.matchAll(/(?<!data-help=)(['"`])help\.([A-Za-z0-9_.]+)\1/g)].map((m) => `help.${m[2]}`);
/** A help key put together at run time (`help.${x}`), which the scan cannot check. */
const builtKeys = (text: string) => [...text.matchAll(/`help\.[^`]*\$\{/g)].map((m) => m[0]);

const helpOf = (l: unknown) => (l as { help: HelpWords }).help;
const sorted = (keys: Iterable<string>) => [...new Set(keys)].sort();
const prefixed = (tree: HelpWords) => sorted([...flattenWords(tree).keys()].map((k) => `help.${k}`));

describe('the help words split (B1)', () => {
  const first = sources.filter(([path]) => isFirstLoad(path));
  const firstKeys = sorted(first.flatMap(([, text]) => helpKeysOf(text)));

  it('finds the first-load files and the help keys they use', () => {
    expect(first.length).toBeGreaterThan(100); // the glob found the sources, so the scan is not vacuous
    expect(firstKeys).toEqual(expect.arrayContaining(['help.forThisScreen', 'help.menuItem', 'help.loadFailed']));
  });

  it('keeps in src/locales exactly the help keys first-load code uses, in both languages', () => {
    expect(prefixed(helpOf(en))).toEqual(firstKeys);
    expect(prefixed(helpOf(ar))).toEqual(firstKeys);
  });

  it('builds no help key at run time in first-load code, so the scan sees every key', () => {
    expect(first.flatMap(([path, text]) => builtKeys(text).map((k) => `${path}: ${k}`))).toEqual([]);
  });

  it('finds every literal help key of the lazy help code in the help words or the shell words', () => {
    const known = new Set([...prefixed(enWords as HelpWords), ...firstKeys]);
    const lazy = sources.filter(([path]) => !isTest(path) && isLazyHelp(path));
    expect(lazy.flatMap(([path, text]) => helpKeysOf(text).filter((k) => !known.has(k)).map((k) => `${path}: ${k}`))).toEqual([]);
  });

  it('holds no key in both places', () => {
    const shell = new Set(prefixed(helpOf(en)));
    expect(prefixed(enWords as HelpWords).filter((k) => shell.has(k))).toEqual([]);
  });

  it('reads keys, not anchors or paths', () => {
    expect(helpKeysOf(`t('help.title'); <x i18nKey="help.a.b" message="help.loadFailed" data-help="help.search" />; import '@/help/shell/x';`))
      .toEqual(['help.title', 'help.a.b', 'help.loadFailed']);
    expect(builtKeys('t(`help.path.${role}`); t(`help.title`)')).toEqual(['`help.path.${']);
  });
});

/**
 * Review fix round 1, item 2: what HelpPages and the drawer show before the content (and so the help words) has loaded, or after it failed,
 * may use shell words only. How the check is made reliable:
 * 1. Nothing in this file adds the help words to the app's i18n (no loadHelp, no registerHelpWords on it), so a help word renders as its raw
 *    key here; the first test proves that, and that the scan below catches such a key.
 * 2. Every state outside the content-loaded branch is rendered: all five help pages and the drawer, loading and failed, in both languages.
 * 3. The markup is searched for a raw `help.` key (the data-help anchors taken out first), and must hold the shell words it is meant to
 *    show, so a render that shows nothing fails as well.
 */
describe('help before its words are there (fix round 1)', () => {
  type State = 'loading' | 'failed';
  const client = (state: State) => {
    const c = new QueryClient({ defaultOptions: { queries: { retry: false, retryOnMount: false } } });
    if (state === 'failed') {
      for (const lang of ['en', 'ar']) {
        c.getQueryCache().build(c, { queryKey: ['help', lang] }).setState({ status: 'error', error: new Error('offline'), fetchStatus: 'idle' });
      }
    }
    return c;
  };
  const render = (node: ReactNode, state: State) => renderToStaticMarkup(createElement(MantineProvider, {
    children: createElement(QueryClientProvider, { client: client(state), children: createElement(MemoryRouter, { children: node }) }),
  }));
  const rawKeys = (html: string) => [...html.replace(/\sdata-help(?:-[a-z]+)?="[^"]*"/g, '').matchAll(/\bhelp\.[A-Za-z][\w.]*/g)].map((m) => m[0]);
  const PAGES = ['home', 'guide', 'path', 'module', 'new'] as const;
  const noop = () => {};

  afterAll(() => i18n.changeLanguage('en'));

  it('has no help words in the app\'s i18n here, so a help word would show as its key and be caught', () => {
    expect(i18n.exists('help.menuItem')).toBe(true);
    expect(i18n.exists('help.thisScreen')).toBe(false);
    expect(rawKeys(`<p data-help="help.search">${i18n.t('help.thisScreen')}</p>`)).toEqual(['help.thisScreen']);
  });

  for (const lang of ['en', 'ar'] as const) {
    it(`shows only shell words on every help page and in the drawer while loading or failed (${lang})`, async () => {
      await i18n.changeLanguage(lang);
      const t = i18n.getFixedT(lang);
      for (const state of ['loading', 'failed'] as const) {
        const renders = [
          ...PAGES.map((page) => [`page ${page}`, render(createElement(HelpPages, { page }), state)] as const),
          ...[false, true].map((isPhone) => [`drawer${isPhone ? ' (phone)' : ''}`, render(createElement(HelpDrawerView, {
            opened: true, onClose: noop, isPhone, failed: state === 'failed', onFailedClose: noop, inPlace: true,
          }), state)] as const),
          // Task 5: the phone's help pages and help sheet.
          ...(['home', 'guide', 'new'] as const).map((page) => [`phone page ${page}`, render(createElement(TechHelpPages, { page }), state)] as const),
          ['phone sheet', render(createElement(TechHelpSheetView, { opened: true, onClose: noop, failed: state === 'failed', onFailedClose: noop, inPlace: true }), state)] as const,
        ];
        for (const [what, html] of renders) {
          expect(rawKeys(html), `${what}, ${state}`).toEqual([]);
          expect(html, `${what}, ${state}`).toContain(t('help.menuItem'));
          if (state === 'failed') expect(html, `${what}, ${state}`).toContain(t('help.loadFailed'));
          else expect(html, `${what}, ${state}`).toContain('mantine-Loader');
        }
      }
    });
  }
});

describe('the help word files', () => {
  it('have the same keys and values, and Arabic in the Arabic (the plugin runs the same check on every build)', () => {
    expect(validateWords({ en: enWords, ar: arWords })).toEqual([]);
    expect(prefixed(arWords as HelpWords)).toEqual(prefixed(enWords as HelpWords));
  });

  it('name a missing key, an empty or non-text value, other {{values}} and mostly English Arabic', () => {
    expect(validateWords({
      en: { a: 'One', b: { c: 'Two {{n}}' }, d: 'Three', e: 'Four' },
      ar: { a: '', b: { c: 'اثنان {{count}}' }, e: ['أربعة'], f: 'Done' } as unknown as HelpWords,
    })).toEqual([
      'words/ar.json: a is empty',
      'words/ar.json: e is not text',
      'words/ar.json: d is missing',
      'words/ar.json: e is missing',
      'words/en.json: f is missing',
      'words/ar.json: b.c has other {{values}} than the English',
      'words/ar.json: f is mostly English (0 % Arabic letters)',
    ]);
    expect(validateWords({ en: 'x', ar: null })).toEqual(['words/en.json: is not an object of texts', 'words/ar.json: is not an object of texts']);
  });
});

describe('registerHelpWords', () => {
  const app = async () => {
    const i18n = createInstance();
    await i18n.init({ lng: 'en', fallbackLng: 'en', resources: { en: { translation: structuredClone(en) }, ar: { translation: structuredClone(ar) } } });
    return i18n;
  };

  it('adds the help words under help and keeps the shell words', async () => {
    const i18n = await app();
    expect(i18n.t('help.thisScreen')).toBe('help.thisScreen'); // not there before help loads
    registerHelpWords(i18n, 'en', enWords);
    registerHelpWords(i18n, 'ar', arWords);
    for (const [lang, words, locale] of [['en', enWords, en], ['ar', arWords, ar]] as const) {
      const t = i18n.getFixedT(lang);
      for (const [k, v] of flattenWords(words as HelpWords)) expect(t(`help.${k}`)).toBe(v);
      for (const [k, v] of flattenWords(helpOf(locale))) expect(t(`help.${k}`)).toBe(v);
      expect(t('common.back')).toBe((locale as unknown as { common: { back: string } }).common.back);
    }
    expect(i18n.getFixedT('en')('help.readInAr')).toBe('Read in العربية');
  });

  it('never overwrites a shell word with a help word of the same key', async () => {
    const i18n = await app();
    registerHelpWords(i18n, 'en', { forThisScreen: 'Something else', title: 'Help and guides' });
    expect(i18n.t('help.forThisScreen')).toBe(en.help.forThisScreen);
    expect(i18n.t('help.title')).toBe('Help and guides');
  });
});
