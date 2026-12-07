import { queryOptions, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import i18n from '@/i18n';
import type { HelpContent, Lang } from './types';
import { registerHelpWords } from './registerWords';

/**
 * One language's help content, downloaded the first time it is needed: two literal branches (B2), so an English user never downloads the
 * Arabic text, and the build's guard can find each language module in a chunk of its own. The module's help words are added to the app's
 * translations before the content is handed over, so no help page or drawer shows before its words are there (B1).
 */
export const loadHelp = (lang: Lang): Promise<HelpContent> =>
  (lang === 'ar' ? import('virtual:cmx-help/ar') : import('virtual:cmx-help/en')).then((m) => {
    registerHelpWords(i18n, lang, m.words);
    return m.default;
  });

/** The help's language for the app's language. */
const helpLang = (language: string): Lang => (language === 'ar' ? 'ar' : 'en');

/**
 * The query of one language's help content; it never goes stale while the app runs. It loads with no signal too (`networkMode: 'always'`):
 * the content is files the app keeps (the phone's precache), so the query must not wait for the browser to be online again.
 */
const helpQuery = (lang: Lang) => queryOptions({ queryKey: ['help', lang], queryFn: () => loadHelp(lang), staleTime: Infinity, networkMode: 'always' });

/** The help content in `lang`, by default the app's language. */
export function useHelpContent(lang?: Lang) {
  const { i18n: current } = useTranslation(); // re-renders on a language change
  return useQuery(helpQuery(lang ?? helpLang(current.language)));
}

/**
 * Forgets a failed load of the help in the app's language and loads it again. The content never goes stale, so without this a failure
 * would stay until the page is reloaded (Close on the drawer's failure message calls it).
 */
export function useRetryHelp(): () => void {
  const { i18n: current } = useTranslation();
  const client = useQueryClient();
  const lang = helpLang(current.language);
  return useCallback(() => { void client.resetQueries({ queryKey: helpQuery(lang).queryKey }); }, [client, lang]);
}

/**
 * Starts loading the help in `language`. The shell calls it when help opens, so the content downloads alongside the drawer's own file,
 * not after it. Already loaded, it does nothing; after a failure, it tries again.
 */
export function prefetchHelp(client: QueryClient, language: string): Promise<void> {
  return client.prefetchQuery(helpQuery(helpLang(language)));
}
