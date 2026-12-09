import i18n from '@/i18n';
import { numberLocale } from '@/language';

/** What `/auth/me` says about the organization's subscription (0.29.4). The state is the server's enum name; dates are yyyy-MM-dd or null. */
export type Subscription = {
  state: string; endsOn: string | null; readOnlyUntil: string | null; setup?: boolean;
  /** Shadow sync (0.45.0): CMX copies the data from the live 4CSQL every night and people can look but not change. */
  shadow?: boolean; lastCopyAt?: string | null;
  /** A practice copy (0.45.0): nothing here is real, nothing is sent to anyone. */
  practice?: boolean;
};

/**
 * The line shown at the top of every page while the organization is read-only (the 14 days after its end date), or null in any other
 * state. Suspended organizations can't sign in, and an ending-soon one is told by e-mail, so only ReadOnly has a banner.
 * <c>inVisit</c>: the page is a CWorks support visit (0.30.1).
 */
export function subscriptionBanner(s: Subscription | null | undefined, formatDate: (iso: string) => string, inVisit = false, timeZone?: string): string | null {
  // Precedence (0.45.0): read-only, then shadow sync (shown in a support visit too), then setup (not in a visit), then a practice copy.
  if (s?.state === 'ReadOnly') {
    return i18n.t('subscription.readOnlyBanner', {
      endsOn: s.endsOn ? formatDate(s.endsOn) : '—',
      until: s.readOnlyUntil ? formatDate(s.readOnlyUntil) : '—',
    });
  }
  // While CWorks copies the organization's data from 4CSQL every night (0.45.0) people can look but not change; the last copy is shown in the organization's zone.
  if (s?.shadow) return s.lastCopyAt ? i18n.t('subscription.shadowBanner', { when: bannerDateTime(s.lastCopyAt, timeZone) }) : i18n.t('subscription.shadowBannerNoCopy');
  // While CWorks moves the organization's data from 4CSQL (0.29.7) people can look but not change; read-only's own line wins over it.
  // CWorks support can change things then (except while an import runs, which the server says), and sees its own strip instead (0.30.1).
  if (s?.setup && !inVisit) return i18n.t('subscription.setupBanner');
  return s?.practice ? i18n.t('subscription.practiceBanner') : null;
}

/** A formatter for the moment in `timeZone`; the browser's zone when it is empty or one this browser doesn't know (M13-1). */
const momentFormat = (timeZone?: string): Intl.DateTimeFormat => {
  const options: Intl.DateTimeFormatOptions = { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' };
  const locale = numberLocale() ?? 'en-GB';
  if (!timeZone) return new Intl.DateTimeFormat(locale, options);
  try { return new Intl.DateTimeFormat(locale, { ...options, timeZone }); }
  catch (e) {
    if (e instanceof RangeError) return new Intl.DateTimeFormat(locale, options);
    throw e;
  }
};

/** "9 Dec 2026, 22:05": a moment in the organization's time zone (the browser's when none, or an unknown one, is given), Latin digits in Arabic too. */
export const bannerDateTime = (iso: string, timeZone?: string): string => {
  const parts = momentFormat(timeZone).formatToParts(new Date(iso));
  const p = (t: string) => parts.find((x) => x.type === t)?.value ?? '';
  return `${p('day')} ${p('month')} ${p('year')}${i18n.language === 'ar' ? '،' : ','} ${p('hour')}:${p('minute')}`;
};

/** "1 Mar": the day and month, in the language showing (Latin digits in Arabic too, like the rest of the app). */
export const bannerDate = (iso: string): string => {
  const [y, m, d] = iso.split('-').map(Number);
  return new Intl.DateTimeFormat(numberLocale() ?? 'en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(Date.UTC(y, m - 1, d)));
};
