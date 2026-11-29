import { describe, expect, it } from 'vitest';
import type { WorkOrderStatus } from '@/api/types';
import { TECH_BAR_HEIGHT, TECH_NAV_HEIGHT, dueTone, finishToo, jobPageBottom, normalRange, primaryJobAction, secondaryJobAction, syncStrip } from './jobLayout';

const ALL: WorkOrderStatus[] = ['Open', 'InProgress', 'OnHold', 'Completed', 'Closed', 'Cancelled'];

describe('job action bar', () => {
  it('offers the main action for every status', () => {
    const got = Object.fromEntries(ALL.map((s) => [s, primaryJobAction(s)]));
    expect(got).toEqual({ Open: 'start', InProgress: 'finish', OnHold: 'start', Completed: null, Closed: null, Cancelled: null });
  });

  it('offers hold before the work starts and pause (the hold flow) while it runs', () => {
    const got = Object.fromEntries(ALL.map((s) => [s, secondaryJobAction(s)]));
    expect(got).toEqual({ Open: 'hold', InProgress: 'pause', OnHold: null, Completed: null, Closed: null, Cancelled: null });
  });

  it('keeps Complete reachable where it was before (open or on hold) when Finish is not the main action', () => {
    const got = Object.fromEntries(ALL.map((s) => [s, finishToo(s)]));
    expect(got).toEqual({ Open: true, InProgress: false, OnHold: true, Completed: false, Closed: false, Cancelled: false });
  });

  it('leaves room under the last step for the bar (narrow phones, ruling: page padding = bar + 16)', () => {
    expect(TECH_BAR_HEIGHT).toBe(72);
    expect(TECH_NAV_HEIGHT).toBeGreaterThanOrEqual(48);
    expect(jobPageBottom).toBe(TECH_BAR_HEIGHT + 16);
  });
});

describe('due chip', () => {
  const now = new Date('2026-11-29T10:00:00');
  it('is red when the job is late, yellow otherwise', () => {
    expect(dueTone('2026-11-28', null, now)).toBe('stopped');
    expect(dueTone('2026-11-29', null, now)).toBe('caution');
    expect(dueTone(null, '2026-11-29T09:00:00', now)).toBe('stopped');
    expect(dueTone(null, '2026-11-29T14:00:00', now)).toBe('caution');
    expect(dueTone('2026-12-03', null, now)).toBe('caution');
  });
});

describe('normal reading range', () => {
  it('uses the alert limits, else the alarm limits, and needs both ends', () => {
    expect(normalRange({ alertLow: 24, alertHigh: 27.6, decimals: 1, unit: 'V' })).toBe('24.0–27.6 V');
    expect(normalRange({ alarmLow: 1, alarmHigh: 5, alertHigh: 4 })).toBe('1.00–4.00');
    expect(normalRange({ alertHigh: 4 })).toBeNull();
    expect(normalRange(undefined)).toBeNull();
  });
});

describe('sync strip', () => {
  it('shows when there is no signal or changes wait to be sent', () => {
    expect(syncStrip(true, 0)).toBeNull();
    expect(syncStrip(true, 3)).toBe('waiting');
    expect(syncStrip(false, 0)).toBe('offline');
    expect(syncStrip(false, 2)).toBe('offline');
  });
});
