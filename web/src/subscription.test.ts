import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import i18n from '@/i18n';
import { bannerDate, subscriptionBanner } from './subscription';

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
