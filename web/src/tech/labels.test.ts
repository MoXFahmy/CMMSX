import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { changeLabelKey } from './changeLabel';

/* eslint-disable @typescript-eslint/no-explicit-any */
const sources = Object.values(import.meta.glob(['./*.ts', './*.tsx', '!./*.test.ts'], { query: '?raw', import: 'default', eager: true })) as string[];
const code = sources.join('\n');
const languages: [string, any][] = [['en', en], ['ar', ar]];
/** Looks a key up the way i18next does: nested groups, but a last part may itself contain dots ("photo.add"). */
const find = (tree: any, key: string): unknown => {
  if (tree == null || typeof tree !== 'object') return undefined;
  if (key in tree) return tree[key];
  const parts = key.split('.');
  for (let i = 1; i < parts.length; i++) {
    const head = parts.slice(0, i).join('.');
    if (head in tree) { const v = find(tree[head], parts.slice(i).join('.')); if (v !== undefined) return v; }
  }
  return undefined;
};
const has = (tree: any, key: string) => typeof find(tree, key) === 'string' || typeof find(tree, `${key}_one`) === 'string';

describe('phone labels', () => {
  it('names every change the phone sends on the Sync page, in English and Arabic', () => {
    const families = ['comment', 'labor', 'photo', 'reading', 'request', 'status', 'task', 'tasks', 'part', 'stock', 'po', 'count', 'downtime', 'workorder', 'nameplate', 'lockout', 'tool', 'position', 'checkin'];
    const sent = [...new Set([...code.matchAll(new RegExp(`(?<!\\bt\\()'((?:${families.join('|')})\\.[a-zA-Z]+)'`, 'g'))].map((m) => m[1]))];
    expect(sent.length).toBeGreaterThan(12);
    const missing = languages.flatMap(([lang, tree]) => [...sent, 'file'].filter((type) => !has(tree, `tech.change.${type}`)).map((type) => `${lang}: ${type}`));
    expect(missing).toEqual([]);
  });

  it('has every label the phone screens use, in English and Arabic', () => {
    const keys = [...new Set([...code.matchAll(/\bt\('([a-zA-Z]+(?:\.[a-zA-Z0-9]+)+)'/g)].map((m) => m[1]))];
    expect(keys.length).toBeGreaterThan(50);
    const missing = languages.flatMap(([lang, tree]) => keys.filter((k) => !has(tree, k)).map((k) => `${lang}: ${k}`));
    expect(missing).toEqual([]);
  });

  it('labels part.request and part.request.cancel on the Sync page, in English and Arabic', () => {
    expect(changeLabelKey({ type: 'part.request', payload: { partId: 'p1', quantity: 2 } })).toBe('tech.change.part.request');
    expect(changeLabelKey({ type: 'part.request.cancel', payload: { requestId: 'r1' } })).toBe('tech.change.part.request.cancel');
    const missing = languages.flatMap(([lang, tree]) => ['part.request', 'part.request.cancel'].filter((type) => !has(tree, `tech.change.${type}`)).map((type) => `${lang}: ${type}`));
    expect(missing).toEqual([]);
  });

  it('labels the lock events and their sign-off on the Sync page, in English and Arabic (0.40.0)', () => {
    const types = ['lockout.apply', 'lockout.verify', 'lockout.remove'];
    types.forEach((type) => expect(changeLabelKey({ type, payload: { isolationId: 'i1' } })).toBe(`tech.change.${type}`));
    expect(changeLabelKey({ type: 'photo.add', payload: { kind: 'signature', purpose: 'isolations-removed' } })).toBe('tech.change.lockout.signoff');
    expect(changeLabelKey({ type: 'photo.add', payload: { kind: 'signature' } })).toBe('tech.change.photo.add');
    const missing = languages.flatMap(([lang, tree]) => [...types, 'lockout.signoff'].filter((type) => !has(tree, `tech.change.${type}`)).map((type) => `${lang}: ${type}`));
    expect(missing).toEqual([]);
  });

  it('labels the tool checkout and return on the Sync page, in English and Arabic (0.41.0)', () => {
    const types = ['tool.checkout', 'tool.return'];
    types.forEach((type) => expect(changeLabelKey({ type, payload: { unitId: 'u1' } })).toBe(`tech.change.${type}`));
    const missing = languages.flatMap(([lang, tree]) => types.filter((type) => !has(tree, `tech.change.${type}`)).map((type) => `${lang}: ${type}`));
    expect(missing).toEqual([]);
  });

  it('has every new phone label for qualifications and tools, in English and Arabic (0.41.0)', () => {
    const keys = [...new Set([...code.matchAll(/\bt\('(tech\.(?:tools|qualifications|crew)\.[a-zA-Z0-9.]+)'/g)].map((m) => m[1]))];
    expect(keys.length).toBeGreaterThan(15);
    const missing = languages.flatMap(([lang, tree]) => keys.filter((k) => !has(tree, k)).map((k) => `${lang}: ${k}`));
    expect(missing).toEqual([]);
  });

  it('labels videos and documents as files, not photos', () => {
    expect(changeLabelKey({ type: 'photo.add', payload: { kind: 'file', fileName: 'a.mp4' } })).toBe('tech.change.file');
    expect(changeLabelKey({ type: 'photo.add', payload: { kind: 'photo' } })).toBe('tech.change.photo.add');
    expect(changeLabelKey({ type: 'part.use', payload: {} })).toBe('tech.change.part.use');
  });
});
