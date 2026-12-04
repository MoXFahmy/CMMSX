import { describe, expect, it } from 'vitest';
import { byJob, defaultStage, jobsToMark, type PickRow } from './pickList';

const row = (over: Partial<PickRow>): PickRow => ({
  lineId: 'l', workOrderId: 'w1', workOrderNumber: 'WO-1', title: 'Job', partId: 'p', partNumber: 'P-1', partName: 'Part', unit: 'pc', bin: 'A1', isKit: false,
  stillToIssue: 4, staged: 0, available: 4, short: 0, neededOn: null, late: false, requests: [], stagedAt: null, partsReadyAt: null, ...over,
});

describe('byJob', () => {
  it('byJob keeps bin order inside each job', () => {
    const rows = [row({ lineId: 'a', workOrderNumber: 'WO-2', bin: 'A1' }), row({ lineId: 'b', workOrderNumber: 'WO-1', bin: 'A2' }),
      row({ lineId: 'c', workOrderNumber: 'WO-2', bin: 'B1' }), row({ lineId: 'd', workOrderNumber: 'WO-1', bin: 'C1' })];
    const groups = byJob(rows);
    expect(groups.find((g) => g.workOrderNumber === 'WO-2')!.rows.map((r) => r.lineId)).toEqual(['a', 'c']);
    expect(groups.find((g) => g.workOrderNumber === 'WO-1')!.rows.map((r) => r.lineId)).toEqual(['b', 'd']);
  });

  it('byJob orders jobs by first row', () => {
    const rows = [row({ lineId: 'a', workOrderNumber: 'WO-9' }), row({ lineId: 'b', workOrderNumber: 'WO-1' }), row({ lineId: 'c', workOrderNumber: 'WO-9' })];
    expect(byJob(rows).map((g) => g.workOrderNumber)).toEqual(['WO-9', 'WO-1']);
    expect(byJob([])).toEqual([]);
  });
});

describe('defaultStage', () => {
  it('offers what the store can give, never more than is still to issue', () => {
    expect(defaultStage(row({ stillToIssue: 4, available: 4 }))).toBe(4);
    expect(defaultStage(row({ stillToIssue: 4, available: 1.5, short: 2.5 }))).toBe(1.5);
    expect(defaultStage(row({ stillToIssue: 3, available: 5 }))).toBe(3);
    expect(defaultStage(row({ stillToIssue: 4, available: -1 }))).toBe(0);
  });
  it('shows what is already staged', () => {
    expect(defaultStage(row({ stillToIssue: 4, staged: 2, available: 4 }))).toBe(2);
  });
});

describe('jobsToMark', () => {
  it('lists each job once that has staged parts and is not yet marked ready', () => {
    const rows = [row({ workOrderId: 'w1', staged: 2 }), row({ workOrderId: 'w1', staged: 0 }), row({ workOrderId: 'w2', staged: 1, partsReadyAt: '2026-12-03T08:00:00Z' }),
      row({ workOrderId: 'w3', staged: 0 }), row({ workOrderId: 'w4', staged: 3 })];
    expect(jobsToMark(rows)).toEqual(['w1', 'w4']);
  });
});

describe('pickListLink', () => {
  it('opens the store of the first line still to issue, else any line store', async () => {
    const { pickListLink } = await import('./pickList');
    expect(pickListLink('w1', [{ storeId: 'a', quantity: 2, issued: 2 }, { storeId: 'b', quantity: 3, issued: 1 }])).toBe('/inventory/pick-lists?workOrder=w1&store=b');
    expect(pickListLink('w1', [{ storeId: 'a', quantity: 2, issued: 2 }])).toBe('/inventory/pick-lists?workOrder=w1&store=a');
    expect(pickListLink('w1', [{ storeId: null, quantity: 2, issued: 0 }])).toBeNull();
  });
});
