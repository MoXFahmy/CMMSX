import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { bulkTitle } from './BulkBar';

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
