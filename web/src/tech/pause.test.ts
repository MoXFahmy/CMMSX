import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { pausedKey, stillPaused } from './pause';

const sub = (state: string, setup = false) => ({ state, endsOn: null, readOnlyUntil: null, setup });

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

describe('the phone keeps changes waiting during setup (0.29.7)', () => {
  it('keeps the pause while the organization is being set up, and lets it go when it goes live', () => {
    expect(stillPaused(sub('Active', true))).toBe(true);
    expect(stillPaused(sub('Active', false))).toBe(false);
  });

  it('says setup, not "your subscription ended", while the organization is being set up', () => {
    expect(pausedKey(sub('Active', true))).toBe('subscription.setupPaused');
    expect(pausedKey(sub('ReadOnly', true))).toBe('subscription.paused');
    expect(pausedKey(sub('ReadOnly'))).toBe('subscription.paused');
    expect(pausedKey(undefined)).toBe('subscription.paused');
    for (const l of [en, ar] as { subscription: Record<string, string> }[]) {
      expect(l.subscription.setupPaused).toContain('4CSQL');
      expect(l.subscription.setupPaused).not.toBe(l.subscription.paused);
    }
  });
});
