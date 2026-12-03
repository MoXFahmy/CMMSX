import { describe, expect, it } from 'vitest';
import { entered } from './stockTake';

describe('stock-take lines', () => {
  it('entered sends unchanged lines that have a count', () => {
    const lines = [{ partId: 'a', counted: 5 }, { partId: 'b', counted: 0 }, { partId: 'c', counted: 7 }];
    // A count equal to the system quantity still records that the part was counted; zero is a count too.
    expect(entered(lines).map((l) => l.partId)).toEqual(['a', 'b', 'c']);
  });
  it('entered skips empty lines', () => {
    const lines = [{ partId: 'a', counted: '' as number | '' | null }, { partId: 'b', counted: null }, { partId: 'c', counted: 3 }];
    expect(entered(lines).map((l) => l.partId)).toEqual(['c']);
  });
});
