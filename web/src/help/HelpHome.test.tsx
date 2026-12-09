import { describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { renderHtml } from '@/test/render';
import HelpHome from './HelpHome';
import { registerHelpWords } from './registerWords';
import type { HelpContent } from './types';
import enWords from './words/en.json';
import modulesFile from './modules.json';
import type { ModuleFile } from './types';

const auth = vi.hoisted(() => ({ me: null as { permissions: string[] } | null }));
vi.mock('@/auth/AuthContext', async (orig) => ({ ...(await orig<typeof import('@/auth/AuthContext')>()), useAuth: () => ({ me: auth.me }) }));

// B1: the loader registers the help words before a page renders; here the test does.
registerHelpWords(i18n, 'en', enWords);

const CONTENT: HelpContent = {
  lang: 'en',
  guides: [{
    id: 'stock-receive', kind: 'task', device: 'desktop', module: 'stock', roles: ['storekeeper'], since: '0.43.0', routes: ['/inventory'], permissions: [],
    title: 'Receive delivered parts', summary: 'Book parts into a store.', keywords: [], other: { title: 'استلام القطع', keywords: [] },
    steps: [{ text: 'Press **Stock movement**.', shot: null }], related: [],
  }],
  modules: [{ key: 'stock', icon: 'package', title: '[[nav.inventory]]', text: 'Parts and stores.', other: { title: '[[nav.inventory]]' } }],
  paths: { technician: [], engineer: [], storekeeper: ['stock-receive'], admin: [] },
  synonyms: [],
  whatsNew: [],
};

describe('/help (HelpHome)', () => {
  it('shows a module title written as a [[key]] label in the app\'s words (modules.json, Task 9)', () => {
    const html = renderHtml(<HelpHome content={CONTENT} />);
    expect(html).toContain('>Inventory<');
    expect(html).not.toContain('[[nav.inventory]]');
  });

  // P20: /settings opens for everyone (the Organization tab), so the grid must not mark it closed.
  it('shows no "Not in your role" badge on the settings module for a user without settings.manage (P20), but does on a module they cannot open', () => {
    const real = (modulesFile as ModuleFile[]).filter((m) => m.key === 'settings' || m.key === 'permits')
      .map((m) => ({ key: m.key, icon: m.icon, title: m.title.en, text: m.text.en, anyOf: m.anyOf, other: { title: m.title.ar } }));
    auth.me = { permissions: ['assets.view'] };
    try {
      const html = renderHtml(<HelpHome content={{ ...CONTENT, modules: real }} />);
      const card = (title: string) => html.split('<a ').find((c) => c.includes(`>${title}<`)) ?? '';
      expect(card('Settings')).not.toBe('');
      expect(card('Settings')).not.toContain('Not in your role');
      expect(card('Permits and isolation')).toContain('Not in your role');
    } finally { auth.me = null; }
  });
});
