import { describe, expect, it } from 'vitest';
import { stripLayout } from './strip';

/** 0.42.0 (§7): where each defect sits on the "Along the line" strip; left to right in both languages (C16). */
const item = (fromKm: number, toKm: number | null, closed = false) => ({ id: `${fromKm}`, fromKm, toKm, closed });

describe('the strip layout', () => {
  it('places a point by its share of the range: 7.25 on 0 to 12.5 is 58 %, with no width', () => {
    const [bar] = stripLayout(0, 12.5, [item(7.25, null)]);
    expect(bar).toMatchObject({ leftPct: 58, widthPct: null, closed: false });
  });

  it('places a stretch by its start and its length: 3.1 to 3.4 on 0 to 12.5 is 24.8 % and 2.4 % wide', () => {
    const [bar] = stripLayout(0, 12.5, [item(3.1, 3.4)]);
    expect(bar).toMatchObject({ leftPct: 24.8, widthPct: 2.4 });
  });

  it('gives the same numbers in Arabic: the strip runs left to right in both languages', () => {
    expect(stripLayout(0, 12.5, [item(7.25, null), item(3.1, 3.4)], 'rtl').map((b) => [b.leftPct, b.widthPct])).toEqual([[58, null], [24.8, 2.4]]);
  });

  it('keeps the item and whether it is closed (grey)', () => {
    const closed = item(1, null, true);
    const [bar] = stripLayout(0, 10, [closed]);
    expect(bar.item).toBe(closed);
    expect(bar.closed).toBe(true);
  });

  it('clamps a stretch that reaches outside the range (the range was narrowed later) to the range', () => {
    const [a, b] = stripLayout(2, 12, [item(1, 4), item(10, 15)]);
    expect(a).toMatchObject({ leftPct: 0, widthPct: 20 });
    expect(b).toMatchObject({ leftPct: 80, widthPct: 20 });
  });

  it('leaves out a point, or a whole stretch, outside the range', () => {
    expect(stripLayout(2, 12, [item(1.5, null), item(12.5, null), item(0, 1.9), item(12.1, 14)])).toEqual([]);
  });

  it('keeps a point on either end of the range', () => {
    expect(stripLayout(2, 12, [item(2, null), item(12, null)]).map((b) => b.leftPct)).toEqual([0, 100]);
  });

  it('draws nothing for an empty range', () => {
    expect(stripLayout(5, 5, [item(5, null)])).toEqual([]);
  });
});
