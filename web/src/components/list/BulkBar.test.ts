import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { bulkSections, bulkTitle } from './BulkBar';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');
const row = (id: string) => ({ id, number: id, reason: 'r' });

describe('the title of a bulk answer (0.40.0)', () => {
  it('counts the rows put on hold beside the rows updated, never "0 updated" alone', () => {
    expect(bulkTitle(tEn, { updated: 0, skipped: [], held: [row('a'), row('b')] })).toBe('0 updated, 2 put on hold');
    expect(bulkTitle(tEn, { updated: 3, skipped: [], held: [row('a')] })).toBe('3 updated, 1 put on hold');
    expect(bulkTitle(tAr, { updated: 3, skipped: [], held: [row('a')] })).not.toContain('put on hold');
  });
  it('keeps the skipped count when rows were skipped, and the plain count otherwise', () => {
    expect(bulkTitle(tEn, { updated: 2, skipped: [row('a')], held: [row('b')] })).toBe('2 updated, 1 skipped');
    expect(bulkTitle(tEn, { updated: 2, skipped: [] })).toBe('2 rows updated');
  });
});

describe('the lines of a bulk answer with qualification warnings (0.41.0, F16)', () => {
  const warn = (id: string, sentence: string) => ({ id, number: id, reason: sentence });
  it('lists the warnings after the skipped and held rows, under a title of their own', () => {
    const r = { updated: 2, skipped: [row('a')], held: [row('b')], warnings: [warn('c', 'Ali Hassan has no valid First aid for this job: none recorded.')] };
    const sections = bulkSections(tEn, r);
    expect(sections).toHaveLength(2);
    expect(sections[0].title).toBeUndefined();
    expect(sections[0].lines).toHaveLength(2);
    expect(sections[0].lines[0]).toBe('a: r');
    expect(sections[0].lines[1]).toMatch(/^b: Put on hold/);
    expect(sections[1]).toEqual({ title: '2 updated, but someone lacks a qualification', lines: ['c: Ali Hassan has no valid First aid for this job: none recorded.'] });
  });
  it('gives today\'s lines and title for an answer with no warnings, or an empty list of them', () => {
    const plain = { updated: 2, skipped: [row('a')] };
    expect(bulkSections(tEn, { ...plain, warnings: [] })).toEqual(bulkSections(tEn, plain));
    expect(bulkSections(tEn, plain)).toHaveLength(1);
    expect(bulkSections(tEn, { updated: 2, skipped: [] })).toEqual([]);
    expect(bulkTitle(tEn, { ...plain, warnings: [] })).toBe(bulkTitle(tEn, plain));
  });
  it('shows only the warnings when nothing was skipped, and cuts them at ten', () => {
    const many = Array.from({ length: 12 }, (_, i) => warn(`w${i}`, 'x'));
    const sections = bulkSections(tEn, { updated: 12, skipped: [], warnings: many });
    expect(sections).toHaveLength(1);
    expect(sections[0].lines).toHaveLength(11);
    expect(sections[0].lines[10]).toBe('…and 2 more');
    expect(bulkSections(tAr, { updated: 1, skipped: [], warnings: [warn('w', 'x')] })[0].title).not.toContain('lacks a qualification');
  });
});
