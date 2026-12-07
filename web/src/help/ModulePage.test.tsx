import { MantineProvider } from '@mantine/core';
import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter, Route, Routes } from 'react-router';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import ModulePage from './ModulePage';
import { registerHelpWords } from './registerWords';
import type { HelpContent } from './types';
import enWords from './words/en.json';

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

/** /help/module/<key> as the router serves it. */
const page = (key: string) => renderToStaticMarkup(
  <MantineProvider><MemoryRouter initialEntries={[`/help/module/${key}`]}>
    <Routes><Route path="/help/module/:module" element={<ModulePage content={CONTENT} />} /></Routes>
  </MemoryRouter></MantineProvider>,
);

describe('/help/module/:module (ModulePage)', () => {
  it('shows a module title written as a [[key]] label in the app\'s words (modules.json, Task 9)', () => {
    const html = page('stock');
    expect(html).toContain('>Inventory<');
    expect(html).toContain('Receive delivered parts');
    expect(html).not.toContain('[[nav.inventory]]');
  });
});
