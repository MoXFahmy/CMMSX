import { afterEach, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { classifyAccuracy, fixFromCoords, oldShell, type Fix } from './gps';
import { fixMessage, inheritedLine, positionFields, positionLine, roughNote } from './position';

/**
 * 0.42.0 (§2): the words of a position and the rules of a phone's fix, pure. Every text of the word table is also checked in Arabic.
 */
const en = i18n.getFixedT('en');
const ar = i18n.getFixedT('ar');
const date = () => '3 Dec';

describe('position lines', () => {
  it('says how an own position was set, with its date', () => {
    expect(positionLine({ positionSource: 'Gps', positionAccuracyM: 8, positionSetAt: '2026-12-03T10:00:00Z' }, en, date)).toBe('Exact · from the phone, ±8 m, 3 Dec');
    expect(positionLine({ positionSource: 'Typed', positionAccuracyM: null, positionSetAt: '2026-12-03T10:00:00Z' }, en, date)).toBe('Exact · typed, 3 Dec');
    expect(positionLine({ positionSource: 'Map', positionAccuracyM: null, positionSetAt: '2026-12-03T10:00:00Z' }, en, date)).toBe('Exact · picked on the map, 3 Dec');
    expect(positionLine({ positionSource: 'Import', positionAccuracyM: null, positionSetAt: '2026-12-03T10:00:00Z' }, en, date)).toBe('Exact · imported, 3 Dec');
  });

  it('leaves out what is not known: a position from before 0.42.0 has no source or date', () => {
    expect(positionLine({ positionSource: null, positionAccuracyM: null, positionSetAt: null }, en, date)).toBe('Exact');
    expect(positionLine({ positionSource: 'Typed', positionAccuracyM: null, positionSetAt: null }, en, date)).toBe('Exact · typed');
  });

  it('names the place an inherited position comes from', () => {
    expect(inheritedLine('Packing Hall', en)).toBe('From Packing Hall (approximate)');
  });

  it('says it all in Arabic as the word table has it', () => {
    expect(positionLine({ positionSource: 'Gps', positionAccuracyM: 8, positionSetAt: 'x' }, ar, date)).toBe('دقيق · من الهاتف، ±8 م، 3 Dec');
    expect(positionLine({ positionSource: 'Typed', positionAccuracyM: null, positionSetAt: 'x' }, ar, date)).toBe('دقيق · مُدخل يدوياً، 3 Dec');
    expect(positionLine({ positionSource: 'Map', positionAccuracyM: null, positionSetAt: 'x' }, ar, date)).toBe('دقيق · اختير على الخريطة، 3 Dec');
    expect(positionLine({ positionSource: 'Import', positionAccuracyM: null, positionSetAt: 'x' }, ar, date)).toBe('دقيق · مستورد، 3 Dec');
    expect(inheritedLine('قاعة التعبئة', ar)).toBe('من قاعة التعبئة (تقريبي)');
  });

  it('adds the rough note only to a phone position of 50 m or more', () => {
    expect(roughNote({ positionSource: 'Gps', positionAccuracyM: 49 }, en)).toBeNull();
    expect(roughNote({ positionSource: 'Gps', positionAccuracyM: 50 }, en)).toBe('Rough position (±50 m)');
    expect(roughNote({ positionSource: 'Typed', positionAccuracyM: 80 }, en)).toBeNull();
    expect(roughNote({ positionSource: 'Gps', positionAccuracyM: 80 }, ar)).toBe('موقع تقريبي (±80 م)');
  });
});

describe('accuracy of a phone fix', () => {
  it('classifies by metres: under 50 is fine, 50 to 100 rough, over 100 refused, 1,000 and over is the approximate location', () => {
    expect(classifyAccuracy(49)).toBe('ok');
    expect(classifyAccuracy(50)).toBe('rough');
    expect(classifyAccuracy(100)).toBe('rough');
    expect(classifyAccuracy(101)).toBe('tooRough');
    expect(classifyAccuracy(999)).toBe('tooRough');
    expect(classifyAccuracy(2000)).toBe('approximate');
  });

  it('turns a browser reading into a fix, rounding the accuracy up to whole metres (the server stores whole metres)', () => {
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 7.2 })).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 8, rough: false });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 49.2 })).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 50, rough: true });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 100 })).toMatchObject({ ok: true, accuracyM: 100, rough: true });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 100.4 })).toEqual({ ok: false, reason: 'tooRough', accuracyM: 101 });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 2000 })).toEqual({ ok: false, reason: 'approximate', accuracyM: 2000 });
  });

  it('keeps a reading over 100 m, or Android\'s approximate one, when asked not to refuse it (check-in and distances, D14, C13)', () => {
    const keep = { refuseRough: false };
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 100.4 }, keep)).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 101, rough: true });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 2000 }, keep)).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 2000, rough: true });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 7.2 }, keep)).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 8, rough: false });
    expect(fixFromCoords({ latitude: 0, longitude: 0, accuracy: 5 }, keep)).toEqual({ ok: false, reason: 'unavailable' });
    // The positions rule is untouched: by default a reading over 100 m is refused.
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: 100.4 }, { refuseRough: true })).toEqual({ ok: false, reason: 'tooRough', accuracyM: 101 });
  });

  it('is unavailable when the reading has no usable position', () => {
    expect(fixFromCoords({ latitude: Number.NaN, longitude: 31.2, accuracy: 5 })).toEqual({ ok: false, reason: 'unavailable' });
    expect(fixFromCoords({ latitude: 0, longitude: 0, accuracy: 5 })).toEqual({ ok: false, reason: 'unavailable' });
    expect(fixFromCoords({ latitude: 30.1, longitude: 31.2, accuracy: Number.NaN })).toEqual({ ok: false, reason: 'unavailable' });
  });

  it('knows the app shell from its user agent: older than 0.42.0 cannot use the position', () => {
    expect(oldShell('Mozilla/5.0 (Linux; Android 14) 4CCMMS-Android/0.41.0')).toBe(true);
    expect(oldShell('Mozilla/5.0 (Linux; Android 14) 4CCMMS-Android/0.42.0')).toBe(false);
    expect(oldShell('Mozilla/5.0 (Linux; Android 14) 4CCMMS-Android/0.9.1')).toBe(true);
    expect(oldShell('Mozilla/5.0 (Linux; Android 14) 4CCMMS-Android/0.100.0')).toBe(false);
    expect(oldShell('Mozilla/5.0 (Macintosh) Chrome/130.0 Safari/537.36')).toBe(false);
  });
});

describe('what a fix says', () => {
  const tooRough: Fix = { ok: false, reason: 'tooRough', accuracyM: 101 };
  it('says the GPS text for 101 m, the precise-location text for an approximate one', () => {
    expect(fixMessage(tooRough, en)).toBe("Your phone's position is only good to 101 m. Try outside, or pick on the map.");
    expect(fixMessage({ ok: false, reason: 'approximate', accuracyM: 2000 }, en)).toBe("Allow precise location for CMX in your phone's settings, or pick on the map.");
    expect(fixMessage(tooRough, ar)).toBe('دقة موقع هاتفك 101 م فقط. جرّب في مكان مفتوح، أو اختر على الخريطة.');
    expect(fixMessage({ ok: false, reason: 'approximate', accuracyM: 2000 }, ar)).toBe('اسمح لـ CMX بالموقع الدقيق من إعدادات هاتفك، أو اختر على الخريطة.');
  });

  it('says the reason a position is unavailable, and when the app is too old', () => {
    expect(fixMessage({ ok: false, reason: 'denied' }, en)).toBe('Position unavailable: permission refused');
    expect(fixMessage({ ok: false, reason: 'unavailable' }, en)).toBe('Position unavailable: no signal');
    expect(fixMessage({ ok: false, reason: 'timeout' }, en)).toBe('Position unavailable: timed out');
    expect(fixMessage({ ok: false, reason: 'denied' }, ar)).toBe('الموقع غير متاح: رُفض إذن الموقع');
    expect(fixMessage({ ok: false, reason: 'unavailable' }, ar)).toBe('الموقع غير متاح: لا توجد إشارة');
    expect(fixMessage({ ok: false, reason: 'timeout' }, ar)).toBe('الموقع غير متاح: انتهت المهلة');
    expect(fixMessage({ ok: false, reason: 'oldApp' }, en)).toBe('Update the app to use your position. You can still pick on the map.');
    expect(fixMessage({ ok: false, reason: 'oldApp' }, ar)).toBe('حدّث التطبيق لاستخدام موقعك. ما زال بإمكانك الاختيار على الخريطة.');
  });

  it('shows a good fix as its accuracy and a rough one with the rough note', () => {
    expect(fixMessage({ ok: true, lat: 30, lng: 31, accuracyM: 8, rough: false }, en)).toBe('±8 m');
    expect(fixMessage({ ok: true, lat: 30, lng: 31, accuracyM: 60, rough: true }, en)).toBe('Rough position (±60 m)');
  });
});

describe('the position a form sends', () => {
  const loaded = { latitude: 30.12345678, longitude: 31.98765432 };

  it('sends the loaded pair as loaded when the form shows it unchanged (a box rounded to 6 decimals is not an edit)', () => {
    const sent = positionFields({ latitude: 30.123457, longitude: 31.987654, positionSource: 'Import', positionAccuracyM: null }, loaded);
    expect(sent).toEqual({ latitude: 30.12345678, longitude: 31.98765432, positionSource: 'Import', positionAccuracyM: null });
  });

  it('sends what was typed when it differs from the loaded pair, as typed', () => {
    const sent = positionFields({ latitude: 30.5, longitude: 31.987654, positionSource: 'Typed', positionAccuracyM: null }, loaded);
    expect(sent).toEqual({ latitude: 30.5, longitude: 31.98765432, positionSource: 'Typed', positionAccuracyM: null });
  });

  it('sends a cleared position as nothing, with no source or accuracy', () => {
    expect(positionFields({ latitude: '', longitude: '', positionSource: 'Gps', positionAccuracyM: 8 }, loaded))
      .toEqual({ latitude: null, longitude: null, positionSource: null, positionAccuracyM: null });
  });

  it('keeps the accuracy only with a phone position', () => {
    expect(positionFields({ latitude: 30.1, longitude: 31.2, positionSource: 'Gps', positionAccuracyM: 8 }, null))
      .toEqual({ latitude: 30.1, longitude: 31.2, positionSource: 'Gps', positionAccuracyM: 8 });
    expect(positionFields({ latitude: 30.1, longitude: 31.2, positionSource: 'Map', positionAccuracyM: 8 }, null).positionAccuracyM).toBeNull();
  });
});

afterEach(async () => { await i18n.changeLanguage('en'); });
