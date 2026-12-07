import { describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import { loadHelp } from './content';

// Stand-ins for the two language modules (the real ones are the help plugin's; tests never load them).
vi.mock('virtual:cmx-help/en', () => ({
  default: { lang: 'en', guides: [], modules: [], paths: { technician: [], engineer: [], storekeeper: [], admin: [] }, synonyms: [], whatsNew: [] },
  words: { title: 'Help (test)', hint: { job: 'Open a job first (test)' }, forThisScreen: 'Not the shell word' },
}));
vi.mock('virtual:cmx-help/ar', () => ({
  default: { lang: 'ar', guides: [], modules: [], paths: { technician: [], engineer: [], storekeeper: [], admin: [] }, synonyms: [], whatsNew: [] },
  words: { title: 'المساعدة (اختبار)' },
}));

describe('loadHelp (B1)', () => {
  it('registers the language\'s help words before handing over its content, and keeps the shell words', async () => {
    expect(i18n.getResource('en', 'translation', 'help.title')).toBeUndefined();
    const content = await loadHelp('en');
    expect(content.lang).toBe('en');
    const t = i18n.getFixedT('en');
    expect(t('help.title')).toBe('Help (test)');
    expect(t('help.hint.job')).toBe('Open a job first (test)');
    expect(t('help.forThisScreen')).toBe(en.help.forThisScreen);
    expect(t('help.menuItem')).toBe(en.help.menuItem);
    // Only the language loaded: the Arabic words come with the Arabic module.
    expect(i18n.getResource('ar', 'translation', 'help.title')).toBeUndefined();
    await loadHelp('ar');
    expect(i18n.getResource('ar', 'translation', 'help.title')).toBe('المساعدة (اختبار)');
    expect(i18n.getResource('ar', 'translation', 'help.forThisScreen')).toBeDefined();
  });
});
