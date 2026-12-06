import { isValidElement } from 'react';
import { describe, expect, it } from 'vitest';
import { renderToStaticMarkup } from 'react-dom/server';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { labelKeys, plainHelpText, renderHelpText, tokenize } from './text';

/** A fake `t` that reads a dotted key out of a locale file, as i18next does (a missing key comes back as itself). */
const fake = (tree: unknown) => (key: string): string => {
  let node: unknown = tree;
  for (const part of key.split('.')) node = (node as Record<string, unknown> | undefined)?.[part];
  return typeof node === 'string' ? node : key;
};
const tEn = fake(en);
const tAr = fake(ar);
const html = (text: string, t: (k: string) => string) => renderToStaticMarkup(<>{renderHelpText(text, t)}</>);

describe('help text renderer', () => {
  const text = '**Tap** [[tech.startWork]].';

  it('renders bold as <strong> and the label in each language (test 13)', () => {
    expect(tEn('tech.startWork')).toBe('Start work');
    expect(html(text, tEn)).toBe('<strong>Tap</strong> Start work.');
    expect(html(text, tAr)).toBe(`<strong>Tap</strong> ${ar.tech.startWork}.`);
    expect(ar.tech.startWork).not.toBe(en.tech.startWork);
  });

  it('shows HTML as text, never as markup', () => {
    const out = html('<img src=x onerror=alert(1)> **<b>hi</b>**', tEn);
    expect(out).not.toContain('<img');
    expect(out).not.toContain('<b>');
    expect(out).toContain('&lt;img src=x onerror=alert(1)&gt;');
    expect(out).toContain('<strong>&lt;b&gt;hi&lt;/b&gt;</strong>');
  });

  it('gives plain text for search, alt text and Ask CMX', () => {
    expect(plainHelpText(text, tEn)).toBe('Tap Start work.');
    expect(plainHelpText(text, tAr)).toBe(`Tap ${ar.tech.startWork}.`);
    expect(plainHelpText('Only words', tEn)).toBe('Only words');
  });

  it('lists the label keys, once each, in order', () => {
    expect(labelKeys(text)).toEqual(['tech.startWork']);
    expect(labelKeys('[[b.x]] and **[[a.y]]** and [[b.x]]')).toEqual(['b.x', 'a.y']);
    expect(labelKeys('no labels')).toEqual([]);
  });

  it('keeps bold on a label inside bold', () => {
    expect(tokenize('**[[tech.startWork]]**')).toEqual([{ kind: 'label', value: 'tech.startWork', bold: true }]);
    expect(html('Tap **[[tech.startWork]]** now', tEn)).toBe('Tap <strong>Start work</strong> now');
    expect(html('**Tap [[tech.startWork]] twice**', tEn)).toBe('<strong>Tap Start work twice</strong>');
  });

  it('tokenizes text, bold and labels', () => {
    expect(tokenize(text)).toEqual([
      { kind: 'bold', value: 'Tap' },
      { kind: 'text', value: ' ' },
      { kind: 'label', value: 'tech.startWork' },
      { kind: 'text', value: '.' },
    ]);
    expect(tokenize('')).toEqual([]);
  });

  it('treats an unpaired ** and a malformed [[ ]] as plain text', () => {
    expect(plainHelpText('Tap **Start', tEn)).toBe('Tap **Start');
    expect(plainHelpText('Tap [[not a key]]', tEn)).toBe('Tap [[not a key]]');
    expect(tokenize('a ** b ** c ** d')).toEqual([{ kind: 'text', value: 'a ' }, { kind: 'bold', value: ' b ' }, { kind: 'text', value: ' c ** d' }]);
  });

  it('shows the key itself when a label is missing, as i18next does', () => {
    expect(plainHelpText('[[no.such.key]]', tEn)).toBe('no.such.key');
  });

  it('returns React nodes, not a string', () => {
    expect(isValidElement(renderHelpText(text, tEn))).toBe(true);
  });
});
