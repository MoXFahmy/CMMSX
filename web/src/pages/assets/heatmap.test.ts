import { describe, expect, it } from 'vitest';
import { QUEUES, cellRiskBand, gridOf, listLink, queueLink, queueOf, tabOf, trendRightAxis } from './heatmap';
import { missingQueues } from './health';

const cell = (consequence: number, likelihood: number, count: number) => ({ consequence, likelihood, count });

describe('heat map grid (0.37.0)', () => {
  it('puts likelihood 5 on the top row and consequence 1 in the first column', () => {
    const grid = gridOf({ cells: [cell(1, 5, 7), cell(5, 1, 3), cell(2, 3, 4), cell(5, 5, 9), cell(1, 1, 2)] });
    expect(grid).toHaveLength(5);
    expect(grid.every((r) => r.length === 5)).toBe(true);
    expect(grid[0][0]).toBe(7);  // consequence 1, likelihood 5: top left
    expect(grid[0][4]).toBe(9);  // consequence 5, likelihood 5: top right
    expect(grid[2][1]).toBe(4);  // consequence 2, likelihood 3: middle row, second column
    expect(grid[4][0]).toBe(2);  // consequence 1, likelihood 1: bottom left
    expect(grid[4][4]).toBe(3);  // consequence 5, likelihood 1: bottom right
  });
  it('is all zeros for a map with no cells, and ignores a cell outside 1 to 5', () => {
    expect(gridOf({ cells: [] }).flat().every((n) => n === 0)).toBe(true);
    expect(gridOf({ cells: [cell(0, 3, 5), cell(3, 6, 5)] }).flat().reduce((a, b) => a + b, 0)).toBe(0);
  });
  it('adds up the counts of a repeated cell', () => {
    expect(gridOf({ cells: [cell(3, 3, 2), cell(3, 3, 5)] })[2][2]).toBe(7);
  });
});

describe('cell risk band', () => {
  it('uses the product against the four cut points', () => {
    expect(cellRiskBand(5, 5)).toBe('veryHigh');
    expect(cellRiskBand(1, 4)).toBe('low');
    expect(cellRiskBand(2, 2)).toBe('low');
    expect(cellRiskBand(1, 5)).toBe('medium');
    expect(cellRiskBand(3, 3)).toBe('medium');
    expect(cellRiskBand(2, 5)).toBe('high');
    expect(cellRiskBand(3, 4)).toBe('high');
    expect(cellRiskBand(3, 5)).toBe('veryHigh');
    expect(cellRiskBand(4, 4)).toBe('veryHigh');
  });
});

describe('links into the page (R20)', () => {
  it('opens the ranked list at a cell, by consequence and likelihood', () => {
    expect(listLink(4, 2)).toBe('/assets/health?tab=list&consequence=4&likelihood=2');
  });
  it('opens one data-quality queue', () => {
    expect(queueLink('no-install-date')).toBe('/assets/health?tab=quality&queue=no-install-date');
  });
  it('reads the tab and queue from the address, falling back to the heat map and the first queue', () => {
    expect(tabOf('quality')).toBe('quality');
    expect(tabOf('list')).toBe('list');
    expect(tabOf('nonsense')).toBe('heatmap');
    expect(tabOf(null)).toBe('heatmap');
    expect(queueOf('not-assessed')).toBe('not-assessed');
    expect(queueOf('x')).toBe('no-install-date');
    expect(queueOf(null)).toBe('no-install-date');
    expect(QUEUES).toEqual(['no-install-date', 'no-expected-life', 'not-assessed', 'missing-specifications', 'below-what-stops']);
  });
});

describe('what a missing contributor links to', () => {
  it('sends a missing age to the queue for the input that is missing', () => {
    expect(missingQueues('age', { effectiveAge: null, expectedLife: 10 })).toEqual(['no-install-date']);
    expect(missingQueues('age', { effectiveAge: 4, expectedLife: null })).toEqual(['no-expected-life']);
    expect(missingQueues('age', { effectiveAge: null, expectedLife: null })).toEqual(['no-install-date', 'no-expected-life']);
    expect(missingQueues('age', null)).toEqual(['no-install-date', 'no-expected-life']);
  });
  it('has no queue for inputs that are records of work', () => {
    for (const key of ['pm', 'breakdowns', 'readings', 'backlog', 'downtime', 'cost', 'steps']) expect(missingQueues(key, {})).toEqual([]);
  });
});

describe('trend axes', () => {
  it('keeps the 0 to 100 axis on the right left to right', () => {
    expect(trendRightAxis('ltr')).toEqual({ domain: [0, 100] });
  });
  it('moves the 0 to 100 axis to the left right to left, so it does not sit on the count axis', () => {
    const a = trendRightAxis('rtl');
    expect(a.domain).toEqual([0, 100]);
    expect('orientation' in a && a.orientation).toBe('left');
  });
});
