import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import i18n from '@/i18n';
import type { HelpContent, Lang } from './types';
import { registerHelpWords } from './words';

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

/** The help content in `lang`, by default the app's language; it never changes while the app runs. */
export function useHelpContent(lang?: Lang) {
  const { i18n: current } = useTranslation(); // re-renders on a language change
  const l: Lang = lang ?? (current.language === 'ar' ? 'ar' : 'en');
  return useQuery({ queryKey: ['help', l], queryFn: () => loadHelp(l), staleTime: Infinity });
}
