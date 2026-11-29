import { describe, expect, it } from 'vitest';
import type { Dashboard } from '@/api/types';
import { attentionItems } from './attention';

type Urgent = Dashboard['work']['urgent'][number];
const wo = (id: string, priority: Urgent['priority'], dueDate?: string, extra: Partial<Urgent> = {}): Urgent =>
  ({ id, number: `WO-${id}`, title: `Job ${id}`, priority, status: 'Open', dueDate, ...extra });

describe('attentionItems', () => {
  const today = '2026-11-29';

  it('puts the most days late first, then the work that is not late', () => {
    const items = attentionItems([
      wo('a', 'Urgent', '2026-12-02'), // not late
      wo('b', 'Medium', '2026-11-26'), // 3 days late
      wo('c', 'High', '2026-11-28'),   // 1 day late
    ], today);
    expect(items.map((i) => i.id)).toEqual(['b', 'c', 'a']);
    expect(items.map((i) => i.daysLate)).toEqual([3, 1, 0]);
    expect(items.map((i) => i.late)).toEqual([true, true, false]);
  });

  it('work with no due date is not late and sorts after the late work', () => {
    const items = attentionItems([wo('n', 'Urgent'), wo('l', 'Low', '2026-11-20')], today);
    expect(items.map((i) => i.id)).toEqual(['l', 'n']);
    expect(items[1]).toMatchObject({ late: false, daysLate: 0 });
  });

  it('due today is not late', () => {
    expect(attentionItems([wo('t', 'High', '2026-11-29')], today)[0]).toMatchObject({ late: false, daysLate: 0 });
  });

  it('breaks ties by priority (Urgent first), then by the earlier due date', () => {
    const items = attentionItems([
      wo('low', 'Low', '2026-12-05'), wo('hi', 'High', '2026-12-09'), wo('urg', 'Urgent', '2026-12-30'), wo('hi2', 'High', '2026-12-01'),
    ], today);
    expect(items.map((i) => i.id)).toEqual(['urg', 'hi2', 'hi', 'low']);
  });

  it('counts whole days across a clock change and reads a date-time due date by its date', () => {
    expect(attentionItems([wo('x', 'Low', '2026-03-20T22:00:00Z')], '2026-04-05')[0].daysLate).toBe(16);
  });

  it('keeps what the list needs', () => {
    expect(attentionItems([wo('a', 'High', '2026-11-28', { assetNumber: 'AST-1', status: 'InProgress' })], today)[0])
      .toEqual({ id: 'a', number: 'WO-a', title: 'Job a', assetNumber: 'AST-1', late: true, daysLate: 1, priority: 'High', status: 'InProgress' });
  });
});
