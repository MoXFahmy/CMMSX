import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import i18n from '@/i18n';
import { bannerDate, bannerDateTime, subscriptionBanner } from './subscription';

const sub = (state: string, setup = false) => ({ state, endsOn: '2027-03-01', readOnlyUntil: '2027-03-15', setup });
const day = (iso: string) => ({ '2027-03-01': '1 Mar', '2027-03-15': '15 Mar' }[iso] ?? iso);

describe('subscriptionBanner (0.29.4)', () => {
  it('a read-only organization sees when the subscription ended and until when the data can be viewed and exported', () => {
    expect(subscriptionBanner({ state: 'ReadOnly', endsOn: '2027-03-01', readOnlyUntil: '2027-03-15' }, day))
      .toBe('Your CMX subscription ended on 1 Mar. You can view and export your data until 15 Mar. Contact CWorks to renew.');
  });

  it('shows nothing in any other state, or before the profile has loaded', () => {
    for (const state of ['Active', 'EndingSoon', 'Suspended', 'DueForDeletion']) {
      expect(subscriptionBanner({ state, endsOn: '2027-03-01', readOnlyUntil: '2027-03-15' }, day)).toBeNull();
    }
    expect(subscriptionBanner(undefined, day)).toBeNull();
  });

  it('setup banner shows during setup', () => {
    expect(subscriptionBanner(sub('Active', true), day)).toBe('CWorks is moving your data from 4CSQL. You can look around; changes open when CWorks finishes.');
    expect(subscriptionBanner(sub('EndingSoon', true), day)).toContain('moving your data from 4CSQL');
    expect(subscriptionBanner(sub('Active', false), day)).toBeNull();
    expect(subscriptionBanner({ state: 'Active', endsOn: null, readOnlyUntil: null }, day)).toBeNull();
  });

  it('shows no setup banner in a CWorks support visit (0.30.1): support can change things, and sees its own strip', () => {
    expect(subscriptionBanner(sub('Active', true), day, true)).toBeNull();
    expect(subscriptionBanner(sub('EndingSoon', true), day, true)).toBeNull();
    // Read-only stays, in a visit too.
    expect(subscriptionBanner(sub('ReadOnly', true), day, true)).toBe('Your CMX subscription ended on 1 Mar. You can view and export your data until 15 Mar. Contact CWorks to renew.');
    expect(subscriptionBanner(sub('ReadOnly'), day, true)).toContain('Your CMX subscription ended');
    // The organization's own people still see the setup banner.
    expect(subscriptionBanner(sub('Active', true), day, false)).toContain('moving your data from 4CSQL');
  });

  it('read-only banner wins over setup', () => {
    expect(subscriptionBanner(sub('ReadOnly', true), day)).toBe('Your CMX subscription ended on 1 Mar. You can view and export your data until 15 Mar. Contact CWorks to renew.');
  });

  it('has the setup sentence in both languages', () => {
    expect((ar as { subscription: { setupBanner: string } }).subscription.setupBanner)
      .toBe('تنقل CWorks بياناتك من 4CSQL. يمكنك الاطلاع على كل شيء، وستُتاح التعديلات عندما تنتهي CWorks.');
  });

  it('has the sentence in Arabic with both dates', () => {
    const text = (ar as { subscription: { readOnlyBanner: string } }).subscription.readOnlyBanner;
    expect(text).toContain('{{endsOn}}');
    expect(text).toContain('{{until}}');
    expect((en as { subscription: { readOnlyBanner: string } }).subscription.readOnlyBanner).toContain('{{until}}');
  });

  it('writes the banner dates with Latin digits in Arabic too, like the rest of the app', async () => {
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try { expect(bannerDate('2027-03-01')).toMatch(/^1 /); expect(bannerDate('2027-03-15')).not.toMatch(/[\u0660-\u0669]/); }
    finally { await i18n.changeLanguage(before); }
    expect(bannerDate('2027-03-01')).toBe('1 Mar');
  });
});

describe('shadow and practice banners (0.45.0)', () => {
  const shadow = (extra: object = {}) => ({ state: 'Active', endsOn: null, readOnlyUntil: null, setup: true, shadow: true, lastCopyAt: '2026-12-09T20:05:00Z', ...extra });
  const inCairo = (s: ReturnType<typeof shadow> | { state: string; endsOn: null; readOnlyUntil: null; practice: boolean }, inVisit = false) =>
    subscriptionBanner(s, day, inVisit, 'Africa/Cairo');

  it('shadow banner with the last copy', async () => {
    // 20:05 UTC is 22:05 in Cairo in December (UTC+2).
    expect(inCairo(shadow())).toBe('Your data is copied from 4CSQL every night (last copy: 9 Dec 2026, 22:05). Keep working in 4CSQL; changes open in CMX on switch day.');
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try {
      const text = inCairo(shadow()) ?? '';
      expect(text).toContain('آخر نسخة:');
      expect(text).toContain('22:05');
      expect(text).not.toMatch(/[\u0660-\u0669]/);
    } finally { await i18n.changeLanguage(before); }
  });

  it('shadow banner before the first copy', () => {
    expect(inCairo(shadow({ lastCopyAt: null }))).toBe('Your data is copied from 4CSQL every night. Keep working in 4CSQL; changes open in CMX on switch day.');
    expect(inCairo(shadow({ lastCopyAt: undefined }))).not.toContain('last copy');
  });

  it('read-only wins over shadow', () => {
    expect(inCairo(shadow({ state: 'ReadOnly', endsOn: '2027-03-01', readOnlyUntil: '2027-03-15' }))).toContain('Your CMX subscription ended');
  });

  it('shadow shows in a visit, and comes before setup', () => {
    expect(inCairo(shadow(), true)).toContain('copied from 4CSQL every night');
    expect(inCairo(shadow({ setup: false }), false)).toContain('copied from 4CSQL every night');
    expect(inCairo(shadow())).not.toContain('moving your data');
  });

  it('practice banner', async () => {
    const practice = { state: 'Active', endsOn: null, readOnlyUntil: null, practice: true };
    expect(inCairo(practice)).toBe('Practice copy: nothing here is real, and nothing is sent to anyone.');
    expect(inCairo(practice, true)).toBe('Practice copy: nothing here is real, and nothing is sent to anyone.');
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try { expect(inCairo(practice)).toBe('نسخة تدريب: لا شيء هنا حقيقي، ولا يُرسل أي شيء إلى أي أحد.'); } finally { await i18n.changeLanguage(before); }
  });

  it('setup still wins over practice, and nothing is shown otherwise', () => {
    expect(inCairo({ ...shadow({ shadow: false }), practice: true } as never)).toContain('moving your data');
    expect(inCairo({ state: 'Active', endsOn: null, readOnlyUntil: null, practice: false })).toBeNull();
  });

  it('falls back to the browser\'s zone when the organization\'s is empty or unknown (M13-1)', () => {
    const iso = '2026-12-09T20:05:00Z';
    expect(bannerDateTime(iso, 'Africa/Cairo')).toBe('9 Dec 2026, 22:05');
    const browser = bannerDateTime(iso);
    expect(() => bannerDateTime(iso, 'Not/AZone')).not.toThrow();
    expect(bannerDateTime(iso, 'Not/AZone')).toBe(browser);
    expect(() => bannerDateTime(iso, '')).not.toThrow();
    expect(bannerDateTime(iso, '')).toBe(browser);
    expect(subscriptionBanner(shadow(), day, false, 'Not/AZone')).toContain(`last copy: ${browser}`);
  });

  it('has the exact words in both languages', () => {
    const sub = (l: unknown) => (l as { subscription: Record<string, string> }).subscription;
    expect(sub(ar).shadowBanner).toBe('تُنسخ بياناتك من 4CSQL كل ليلة (آخر نسخة: {{when}}). واصل العمل في 4CSQL؛ ستُتاح التعديلات في CMX يوم الانتقال.');
    expect(sub(ar).shadowBannerNoCopy).toBe('تُنسخ بياناتك من 4CSQL كل ليلة. واصل العمل في 4CSQL؛ ستُتاح التعديلات في CMX يوم الانتقال.');
    expect(sub(ar).practiceBanner).toBe('نسخة تدريب: لا شيء هنا حقيقي، ولا يُرسل أي شيء إلى أي أحد.');
  });
});
