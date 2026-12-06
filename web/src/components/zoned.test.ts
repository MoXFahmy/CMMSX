import { describe, expect, it } from 'vitest';
import { fmtZoned, toZonedPicker, wallClockDate, zonedPickerToIso } from './zoned';

describe('times on the organization clock (0.40.0)', () => {
  it('shows a time in the organization zone, not the reader\'s', () => {
    expect(fmtZoned('2026-12-05T15:00:00Z', 'Africa/Cairo', 'en-GB')).toContain('17:00');
    expect(fmtZoned('2026-12-05T15:00:00Z', 'UTC', 'en-GB')).toContain('15:00');
    expect(fmtZoned('2026-12-05T15:00:00Z', 'Asia/Tokyo', 'en-GB')).toContain('00:00'); // next day, 00:00
    expect(fmtZoned(null, 'Africa/Cairo')).toBe('—');
  });
  it('shows the Arabic words with the digits 0-9', () => {
    const text = fmtZoned('2026-12-05T15:00:00Z', 'Africa/Cairo', 'ar-EG-u-nu-latn');
    expect(text).toContain('05:00'); // 17:00 on the 12-hour Arabic clock
    expect(text).toContain('ديسمبر');
    expect(text).toMatch(/2026/);
  });
  it('puts a stored time in the picker as the zone\'s wall clock', () => {
    expect(toZonedPicker('2026-12-05T15:00:00Z', 'Africa/Cairo')).toBe('2026-12-05 17:00:00');
    expect(toZonedPicker('2026-07-01T13:00:00Z', 'America/New_York')).toBe('2026-07-01 09:00:00');
    expect(toZonedPicker(null, 'Africa/Cairo')).toBeNull();
  });
  it('reads what was typed in the picker as that zone\'s clock', () => {
    expect(zonedPickerToIso('2026-12-05 17:00:00', 'Africa/Cairo')).toBe('2026-12-05T15:00:00.000Z');
    expect(zonedPickerToIso('2026-07-01 09:00:00', 'America/New_York')).toBe('2026-07-01T13:00:00.000Z');
    expect(zonedPickerToIso('2026-12-05 17:00', 'UTC')).toBe('2026-12-05T17:00:00.000Z');
    expect(zonedPickerToIso('', 'Africa/Cairo')).toBeNull();
    expect(zonedPickerToIso(null, 'Africa/Cairo')).toBeNull();
  });
  it('round-trips: what the issuer types is what the permit shows', () => {
    for (const zone of ['Africa/Cairo', 'UTC', 'America/New_York', 'Asia/Kolkata', 'Pacific/Auckland']) {
      const iso = zonedPickerToIso('2026-12-10 08:30:00', zone)!;
      expect(toZonedPicker(iso, zone), zone).toBe('2026-12-10 08:30:00');
      expect(fmtZoned(iso, zone, 'en-GB'), zone).toContain('08:30');
    }
  });
  it('falls back to the reader\'s own zone for an empty or unknown zone, never throwing', () => {
    expect(zonedPickerToIso('2026-12-10 08:30:00', undefined)).toBe(new Date(2026, 11, 10, 8, 30, 0).toISOString());
    expect(zonedPickerToIso('2026-12-10 08:30:00', 'Not/AZone')).toBe(new Date(2026, 11, 10, 8, 30, 0).toISOString());
    expect(toZonedPicker('2026-12-10T08:30:00Z', 'Not/AZone')).toMatch(/^2026-12-10 /);
  });
  it('gives the picker limits as the zone\'s wall clock', () => {
    const d = wallClockDate(new Date('2026-12-05T15:00:00Z'), 'Africa/Cairo');
    expect([d.getFullYear(), d.getMonth(), d.getDate(), d.getHours(), d.getMinutes()]).toEqual([2026, 11, 5, 17, 0]);
  });
});
