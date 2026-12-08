import type { i18n as I18n } from 'i18next';
import type { Lang } from './types';
import type { HelpWords } from './words';

/**
 * Adds one language's help words under `help`, deep-merged into the app's translations without overwriting a key that is already there
 * (the shell's own help words in src/locales). The help loader calls it before any help page or the drawer shows the content. It lives
 * apart from words.ts, whose checks (and the Arabic rule they use) run only in the build and the tests, so they never reach the browser.
 */
export function registerHelpWords(i18n: Pick<I18n, 'addResourceBundle'>, lang: Lang, words: HelpWords): void {
  i18n.addResourceBundle(lang, 'translation', { help: words }, true, false);
}
