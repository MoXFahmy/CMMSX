import { describe, expect, it } from 'vitest';
import { costLines, plannedToolLine, toolActual } from './woTotals';

describe('work order cost lines', () => {
  it('shows contractor cost so the lines add up to the total', () => {
    const lines = costLines({ laborCost: 100, partsCost: 0, otherCost: 0, contractorCost: 380, totalCost: 480 });
    expect(lines.map((l) => l.key)).toEqual(['wo.laborCost', 'wo.partsCost', 'wo.otherCost', 'contractors.cost']);
    expect(lines.reduce((a, l) => a + l.value, 0)).toBe(480);
  });
  it('leaves contractor out when there is none', () => {
    expect(costLines({ laborCost: 50, partsCost: 10, otherCost: 0, contractorCost: 0, totalCost: 60 }).map((l) => l.key)).toEqual(['wo.laborCost', 'wo.partsCost', 'wo.otherCost']);
  });
});

describe('the planned tool line (0.41.0)', () => {
  it('appears only when the planned tool cost is above zero', () => {
    expect(plannedToolLine({ toolCost: 30 })).toEqual([{ key: 'plan.tools', value: 30 }]);
    expect(plannedToolLine({ toolCost: 0 })).toEqual([]);
    expect(plannedToolLine({})).toEqual([]);
    expect(plannedToolLine({ toolCost: null })).toEqual([]);
  });
  it('adds up the tool charges among the costs', () => {
    expect(toolActual([{ total: 10, toolCheckoutId: 'c1' }, { total: 5 }, { total: 2.5, toolCheckoutId: 'c2' }])).toBe(12.5);
    expect(toolActual([])).toBe(0);
  });
});
