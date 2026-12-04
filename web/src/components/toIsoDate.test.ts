import { describe, expect, it } from 'vitest';
import { toIsoDate } from './utils';

describe('toIsoDate', () => {
  it('keeps the day a Mantine 8 date picker hands back, in any time zone', () => {
    expect(toIsoDate('2027-03-09')).toBe('2027-03-09');
    expect(toIsoDate('2027-01-01')).toBe('2027-01-01');
  });
  it('formats a local date and leaves empty as null', () => {
    expect(toIsoDate(new Date(2027, 2, 9, 0, 30))).toBe('2027-03-09');
    expect(toIsoDate(null)).toBeNull();
    expect(toIsoDate(undefined)).toBeNull();
  });
});
