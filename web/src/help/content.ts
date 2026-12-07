import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import type { HelpContent, Lang } from './types';

/**
 * One language's help content, downloaded the first time it is needed: two literal branches (B2), so an English user never downloads the
 * Arabic text, and the build's guard can find each language module in a chunk of its own.
 */
export const loadHelp = (lang: Lang): Promise<HelpContent> =>
  (lang === 'ar' ? import('virtual:cmx-help/ar') : import('virtual:cmx-help/en')).then((m) => m.default);

/** The help content in `lang`, by default the app's language; it never changes while the app runs. */
export function useHelpContent(lang?: Lang) {
  const { i18n } = useTranslation();
  const l: Lang = lang ?? (i18n.language === 'ar' ? 'ar' : 'en');
  return useQuery({ queryKey: ['help', l], queryFn: () => loadHelp(l), staleTime: Infinity });
}
