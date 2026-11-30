import { describe, expect, it } from 'vitest';
import { stillPaused } from './pause';

const sub = (state: string) => ({ state, endsOn: null, readOnlyUntil: null });

describe('stillPaused (0.29.4)', () => {
  it('keeps the pause while the subscription is read-only or suspended', () => {
    expect(stillPaused(sub('ReadOnly'))).toBe(true);
    expect(stillPaused(sub('Suspended'))).toBe(true);
  });
  it('lets it go after a renewal, and when nothing is known', () => {
    for (const s of ['Active', 'EndingSoon']) expect(stillPaused(sub(s))).toBe(false);
    expect(stillPaused(undefined)).toBe(false);
  });
});
