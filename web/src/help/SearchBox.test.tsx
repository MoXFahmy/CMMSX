import { describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { renderHtml } from '@/test/render';
import { registerHelpWords } from './registerWords';
import { SearchBox } from './SearchBox';
import type { HelpContent } from './types';
import enWords from './words/en.json';

// A server render has no typing and no timers: the box searches for "receive" as if it was typed 120 ms ago.
vi.mock('@mantine/hooks', async (orig) => ({ ...(await orig<typeof import('@mantine/hooks')>()), useDebouncedValue: () => ['receive', () => {}] }));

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

describe('the help search (SearchBox)', () => {
  it('names a hit\'s module, written as a [[key]] label, in the app\'s words (modules.json, Task 9)', () => {
    const html = renderHtml(<SearchBox content={CONTENT} perms={null} onOpen={() => {}} />);
    expect(html).toContain('Receive delivered parts');
    expect(html).toContain('>Inventory<');
    expect(html).not.toContain('[[nav.inventory]]');
  });
});
