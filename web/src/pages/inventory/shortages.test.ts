import { describe, expect, it } from 'vitest';
import { draftsFromShortages, type ShortageRow } from '@/pages/purchasing/purchaseRequests';

const base = { storeId: 'st1', siteId: 's1', short: 2, workOrderId: 'w1', dueDate: null, unitOfMeasure: 'pc' };

describe('short kits', () => {
  it('draftsFromShortages skips kit rows and notes kit parts', () => {
    const rows: ShortageRow[] = [
      { ...base, partId: 'kit', description: 'Overhaul kit', isKit: true },
      { ...base, partId: 'bolt', description: 'Bolt', short: 8, kit: { number: 'OVERHAUL', workOrderNumber: 'WO-7' } },
      { ...base, partId: 'seal', description: 'Seal' },
    ];
    const { drafts, skipped } = draftsFromShortages(rows);
    expect(skipped).toEqual([]);
    expect(drafts).toHaveLength(1);
    expect(drafts[0].lines.map((l) => l.partId)).toEqual(['bolt', 'seal']);
    expect(drafts[0].lines[0].reason).toBe('for kit OVERHAUL on WO-7');
    expect(drafts[0].lines[1].reason).toBe('');
  });

  it('uses the given wording for the note', () => {
    const { drafts } = draftsFromShortages([{ ...base, partId: 'bolt', description: 'Bolt', kit: { number: 'K', workOrderNumber: 'W' } }], (kit, wo) => `${wo}/${kit}`);
    expect(drafts[0].lines[0].reason).toBe('W/K');
  });
});
