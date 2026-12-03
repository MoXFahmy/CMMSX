import { describe, expect, it } from 'vitest';
import type { CycleStoreView } from '@/api/types';
import { weekRows } from './CycleCountsTab';

const view: CycleStoreView = {
  storeId: 's1', code: 'MAIN', name: 'Main', dueToday: 12, overdue: 3, dailyLines: 40, openCycleCountId: null,
  summary: { a: 10, b: 40, c: 200, valueA: 9000, valueB: 800, valueC: 50 },
  nextWeeks: [
    { weekStart: '2026-12-06', a: 2, b: 5, c: 20 }, { weekStart: '2026-12-13', a: 1, b: 4, c: 18 },
    { weekStart: '2026-12-20', a: 0, b: 6, c: 25 }, { weekStart: '2026-12-27', a: 3, b: 3, c: 30 },
  ],
};

describe('cycle counts page', () => {
  it('weekRows lists four weeks with the class split', () => {
    expect(weekRows(view)).toEqual([
      { week: '2026-12-06', a: 2, b: 5, c: 20 }, { week: '2026-12-13', a: 1, b: 4, c: 18 },
      { week: '2026-12-20', a: 0, b: 6, c: 25 }, { week: '2026-12-27', a: 3, b: 3, c: 30 },
    ]);
  });
});
