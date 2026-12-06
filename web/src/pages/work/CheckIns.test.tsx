import { describe, expect, it } from 'vitest';
import '@/i18n';
import i18n from '@/i18n';
import ar from '@/locales/ar.json';
import { renderHtml, withoutStyles } from '@/test/render';
import { CheckInList, type CheckIn } from './CheckIns';

const one: CheckIn = { id: 'c1', at: '2026-12-06T07:12:00Z', employeeName: 'Karim Fathy', distanceM: 40.4, accuracyM: 12, near: true, pointSource: 'Asset' };
const view = (items: CheckIn[], zone?: string) => withoutStyles(renderHtml(<CheckInList items={items} zone={zone} />));

describe('check-ins on a work order (0.42.0)', () => {
  it('shows the time in the organization zone and the distance, never a position', () => {
    const html = view([one], 'Africa/Cairo');
    expect(html).toContain('Check-ins');
    expect(html).toContain('Karim Fathy');
    expect(html).toContain('Checked in 09:12 · 40 m from the job');
    expect(html).not.toMatch(/latitude|longitude/i);
  });
  it('reads the same moment in another zone differently', () => {
    expect(view([one], 'UTC')).toContain('Checked in 07:12 · 40 m from the job');
  });
  it('shows nothing when there are none', () => {
    expect(view([], 'Africa/Cairo')).toBe('');
  });
  it('has the words in Arabic as the word table has them', () => {
    expect(ar.map.checkIns).toBe('تسجيلات الحضور');
    expect(i18n.getFixedT('ar')('map.checkedIn', { time: '09:12', n: 40 })).toBe('سُجّل الحضور 09:12 · على بُعد 40 م من العمل');
  });
});
