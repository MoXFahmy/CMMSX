import i18n from '@/i18n';
import { numberLocale } from '@/language';

/** What `/auth/me` says about the organization's subscription (0.29.4). The state is the server's enum name; dates are yyyy-MM-dd or null. */
export type Subscription = { state: string; endsOn: string | null; readOnlyUntil: string | null };

/**
 * The line shown at the top of every page while the organization is read-only (the 14 days after its end date), or null in any other
 * state. Suspended organizations can't sign in, and an ending-soon one is told by e-mail, so only ReadOnly has a banner.
 */
export function subscriptionBanner(s: Subscription | null | undefined, formatDate: (iso: string) => string): string | null {
  if (s?.state !== 'ReadOnly') return null;
  return i18n.t('subscription.readOnlyBanner', {
    endsOn: s.endsOn ? formatDate(s.endsOn) : '—',
    until: s.readOnlyUntil ? formatDate(s.readOnlyUntil) : '—',
  });
}

/** "1 Mar": the day and month, in the language showing (Latin digits in Arabic too, like the rest of the app). */
export const bannerDate = (iso: string): string => {
  const [y, m, d] = iso.split('-').map(Number);
  return new Intl.DateTimeFormat(numberLocale() ?? 'en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(Date.UTC(y, m - 1, d)));
};
