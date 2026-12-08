import { onlineManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import { loadHelp, prefetchHelp, useRetryHelp } from './content';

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

describe('loading help again (fix round 1)', () => {
  const failed = (client: QueryClient, lang: string) =>
    client.getQueryCache().build(client, { queryKey: ['help', lang] }).setState({ status: 'error', error: new Error('offline'), fetchStatus: 'idle' });

  it('prefetchHelp loads the app\'s language when help opens, and tries again after a failure', async () => {
    const client = new QueryClient();
    await prefetchHelp(client, 'ar');
    expect(client.getQueryData<{ lang: string }>(['help', 'ar'])?.lang).toBe('ar');
    expect(client.getQueryData(['help', 'en'])).toBeUndefined();
    failed(client, 'en');
    await prefetchHelp(client, 'en-GB'); // any language but Arabic reads the English
    expect(client.getQueryState(['help', 'en'])?.status).toBe('success');
  });

  it('useRetryHelp forgets a failed load of the app\'s language, so the next look loads it again', async () => {
    const client = new QueryClient();
    let retry = () => {};
    const Probe = () => { retry = useRetryHelp(); return null; };
    renderToStaticMarkup(createElement(QueryClientProvider, { client, children: createElement(Probe) }));
    failed(client, 'en');
    retry();
    expect(client.getQueryState(['help', 'en'])).toMatchObject({ status: 'pending', error: null });
    await prefetchHelp(client, 'en');
    expect(client.getQueryState(['help', 'en'])?.status).toBe('success');
  });
});

describe('help with no signal (Task 5 fix round 1, I1)', () => {
  it('loads the help content while the browser is offline, as the files are kept on the phone', async () => {
    const client = new QueryClient();
    onlineManager.setOnline(false);
    try {
      await prefetchHelp(client, 'en');
      expect(client.getQueryData<{ lang: string }>(['help', 'en'])?.lang).toBe('en');
      expect(client.getQueryState(['help', 'en'])?.fetchStatus).toBe('idle'); // not paused, waiting for a signal
    } finally {
      onlineManager.setOnline(true);
    }
  });
});
