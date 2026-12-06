import { describe, expect, it } from 'vitest';
import { defaultReturnHours, isToolCost, plannedToolCost, shortageTexts, timeOutHours } from './tools';

describe('planned tool cost', () => {
  it('is planned hours × quantity × the part rate, added up', () => {
    expect(plannedToolCost([{ plannedHours: 2, quantity: 1, rate: 15 }])).toBe(30);
    expect(plannedToolCost([{ plannedHours: 2, quantity: 3, rate: 15 }, { plannedHours: null, quantity: 2, rate: 40 }, { plannedHours: 0.5, quantity: 1, rate: 7.5 }])).toBe(93.75);
    expect(plannedToolCost([])).toBe(0);
  });
});

describe('a tool charge on the costs list', () => {
  it('is a cost that came from a tool checkout', () => {
    expect(isToolCost({ toolCheckoutId: 'c1' })).toBe(true);
    expect(isToolCost({ toolCheckoutId: null })).toBe(false);
    expect(isToolCost({})).toBe(false);
  });
});

describe('the hours a return starts with (the server rule)', () => {
  it('counts 22:00 to 02:00 in Cairo as 4 hours, whatever zone the browser is in', () => {
    // Cairo is UTC+2 in December: 22:00 → 20:00Z, 02:00 next day → 00:00Z.
    expect(defaultReturnHours('2026-12-06T20:00:00Z', '2026-12-07T00:00:00Z', 'Africa/Cairo')).toBe(4);
  });
  it('rounds the time out up to the next quarter hour', () => {
    expect(defaultReturnHours('2026-12-06T08:00:00Z', '2026-12-06T09:01:00Z', 'Africa/Cairo')).toBe(1.25);
    expect(timeOutHours('2026-12-06T08:00:00Z', '2026-12-06T08:15:00Z')).toBe(0.25);
    expect(timeOutHours('2026-12-06T08:00:00Z', '2026-12-06T08:15:01Z')).toBe(0.5);
  });
  it('is 0 when it came back at or before it went out', () => {
    expect(defaultReturnHours('2026-12-06T08:00:00Z', '2026-12-06T08:00:00Z', 'Africa/Cairo')).toBe(0);
    expect(defaultReturnHours('2026-12-06T09:00:00Z', '2026-12-06T08:00:00Z', 'Africa/Cairo')).toBe(0);
  });
  it('caps at 12 hours for each calendar day the checkout spans, in the organization zone', () => {
    // Out 09:00 Cairo one day, back 09:00 two days later: 3 calendar days touched, 48 h out, capped at 36.
    expect(defaultReturnHours('2026-12-06T07:00:00Z', '2026-12-08T07:00:00Z', 'Africa/Cairo')).toBe(36);
    // Same 10 h out inside one day stays 10.
    expect(defaultReturnHours('2026-12-06T06:00:00Z', '2026-12-06T16:00:00Z', 'Africa/Cairo')).toBe(10);
    // 14 h out inside one Cairo day is capped at 12.
    expect(defaultReturnHours('2026-12-06T04:00:00Z', '2026-12-06T18:00:00Z', 'Africa/Cairo')).toBe(12);
  });
  it('counts the days in the organization zone, not UTC', () => {
    // 21:30Z to 22:30Z is 23:30 to 00:30 Cairo: two calendar days, 1 h out, no cap.
    expect(defaultReturnHours('2026-12-06T21:30:00Z', '2026-12-06T22:30:00Z', 'Africa/Cairo')).toBe(1);
  });
});

describe('planned tool shortages', () => {
  it('lists the lines that carry one, as the server worded them', () => {
    expect(shortageTexts([{ shortage: 'Short of 1 on 10 Dec 2026: 2 planned, 1 in Main.' }, { shortage: null }, {}])).toEqual(['Short of 1 on 10 Dec 2026: 2 planned, 1 in Main.']);
  });
});
