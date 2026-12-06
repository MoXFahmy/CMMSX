import { describe, expect, it } from 'vitest';
import { gpsCapable, syncHealth, waitingLevel } from './devices';

const now = Date.parse('2026-12-06T12:00:00Z');
const ago = (hours: number) => new Date(now - hours * 3_600_000).toISOString();

describe('sync health (0.42.0)', () => {
  it('is fine for under a day', () => {
    expect(syncHealth(ago(23), now)).toEqual({ level: 'ok', days: 0 });
    expect(syncHealth(ago(0), now)).toEqual({ level: 'ok', days: 0 });
  });
  it('is amber from 1 to 3 whole days', () => {
    expect(syncHealth(ago(24), now)).toEqual({ level: 'amber', days: 1 });
    expect(syncHealth(ago(3 * 24 + 23), now)).toEqual({ level: 'amber', days: 3 });
  });
  it('is red from 4 days, and when it never synced', () => {
    expect(syncHealth(ago(4 * 24), now)).toEqual({ level: 'red', days: 4 });
    expect(syncHealth(null, now)).toEqual({ level: 'red', days: 0 });
    expect(syncHealth(undefined, now)).toEqual({ level: 'red', days: 0 });
  });
  it('treats a time in the future as fine', () => {
    expect(syncHealth(ago(-5), now)).toEqual({ level: 'ok', days: 0 });
  });
});

describe('waiting to send', () => {
  it('is amber above 0', () => {
    expect(waitingLevel(0)).toBe('none');
    expect(waitingLevel(null)).toBe('none');
    expect(waitingLevel(2)).toBe('amber');
  });
});

describe('GPS on the phone app', () => {
  it('needs the 0.42.0 app; a browser (no app version) is fine', () => {
    expect(gpsCapable('0.41.0')).toBe(false);
    expect(gpsCapable('0.9.5')).toBe(false);
    expect(gpsCapable('0.42.0')).toBe(true);
    expect(gpsCapable('0.42.1')).toBe(true);
    expect(gpsCapable('1.0.0')).toBe(true);
    expect(gpsCapable(null)).toBe(true);
    expect(gpsCapable(undefined)).toBe(true);
  });
});
