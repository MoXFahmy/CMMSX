import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { fixFromCoords } from '@/map/gps';
import { changeLabelKey } from './changeLabel';
import { checkInChange, positionSetChange } from './techMap';

/**
 * 0.42.0 (D14): the two changes the phone's map queues, exactly as the server reads them. The accuracy goes in whole metres, rounded up
 * (the server stores an int), even from a browser reading with a fraction; nothing else of the fix goes with them.
 */
const browserFix = { lat: 30.0444, lng: 31.2357, accuracyM: 8.4 };

describe('the map\'s queued changes', () => {
  it('position.set names the asset or location and carries the point and its accuracy, with no job', () => {
    const c = positionSetChange('asset', 'a1', browserFix);
    expect(c).toEqual({ type: 'position.set', payload: { kind: 'asset', id: 'a1', latitude: 30.0444, longitude: 31.2357, accuracyM: 9 } });
    expect(c).not.toHaveProperty('workOrderId');
    expect(positionSetChange('location', 'l1', { lat: 30.1, lng: 31.1, accuracyM: 12 }))
      .toEqual({ type: 'position.set', payload: { kind: 'location', id: 'l1', latitude: 30.1, longitude: 31.1, accuracyM: 12 } });
  });

  it('checkin.add goes with the job and carries only the point and its accuracy', () => {
    expect(checkInChange('w1', browserFix)).toEqual({ type: 'checkin.add', workOrderId: 'w1', payload: { latitude: 30.0444, longitude: 31.2357, accuracyM: 9 } });
  });

  it('a fix from the device is already whole metres, rounded up', () => {
    const fix = fixFromCoords({ latitude: 30.0444, longitude: 31.2357, accuracy: 8.4 });
    if (!fix.ok) throw new Error('expected a fix');
    expect(checkInChange('w1', fix).payload.accuracyM).toBe(9);
    expect(positionSetChange('asset', 'a1', fix).payload.accuracyM).toBe(9);
  });

  it('names both on the Sync page, in English and Arabic', () => {
    expect(changeLabelKey(positionSetChange('asset', 'a1', browserFix))).toBe('tech.change.position.set');
    expect(changeLabelKey(checkInChange('w1', browserFix))).toBe('tech.change.checkin.add');
    const change = (l: typeof en) => (l.tech as unknown as { change: Record<string, string> }).change;
    expect([change(en)['position.set'], change(en)['checkin.add']]).toEqual(['Position from the phone', 'Check-in']);
    expect([change(ar)['position.set'], change(ar)['checkin.add']]).toEqual(['موقع من الهاتف', 'تسجيل حضور']);
  });
});
