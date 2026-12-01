import type { SecuritySettings } from '@/api/types';

/**
 * What a sign-in answer asks for next: done, a new password first (with the old one), confirming another device's session, the
 * organization's subscription having ended (0.29.4), or an error to show. 0.30.0 adds the second step: a code (`two-step`), setting up the
 * authenticator app first (`two-step-setup`), no way to pass the second step on this device (`two-step-unavailable`), a new password
 * chosen after the second step, without the old one (`new-password`), and this network not being allowed for the person (`network`).
 */
export type SignInStep = 'done' | 'renew' | 'other-session' | 'unconfirmed' | 'ended' | 'network' | 'two-step' | 'two-step-setup' | 'two-step-unavailable' | 'new-password' | 'not-expired' | 'error';

function codeOf(body: unknown): string | undefined {
  return body && typeof body === 'object' && 'code' in body && typeof (body as { code: unknown }).code === 'string' ? (body as { code: string }).code : undefined;
}

export function signInStep(status: number, body: unknown): SignInStep {
  if (status >= 200 && status < 300) return 'done';
  const code = codeOf(body);
  // An administrator's reset (0.30.0) is renewed with the old password, like an expired one.
  if (status === 403 && (code === 'password-expired' || code === 'password-rules' || code === 'password-reset-by-admin')) return 'renew';
  if (status === 403 && (code === 'two-step' || code === 'two-step-setup' || code === 'two-step-unavailable' || code === 'new-password')) return code;
  // The renewal page was used for a password that doesn't need renewing (its rules changed meanwhile): sign in as usual (0.30.0).
  if (status === 403 && code === 'password-not-expired') return 'not-expired';
  if (status === 403 && code === 'email-unconfirmed') return 'unconfirmed';
  if (status === 403 && code === 'subscription-ended') return 'ended';
  // Allowed networks (0.30.0): the server's own words (the reader's language), not the client's fixed "no permission".
  if (status === 403 && code === 'network') return 'network';
  if (status === 409 && code === 'other-session') return 'other-session';
  return 'error';
}

/** The card a step shows (the login page's own stages). */
export type Card = 'renew' | 'unconfirmed' | 'ended' | 'network' | 'other-session' | 'code' | 'setup' | 'new-password' | 'unavailable';

/** Where any answer that isn't done or a plain error leads, from whichever step it came (password, renewing, a code, a passkey). */
export function cardFor(step: SignInStep): Card | null {
  switch (step) {
    case 'renew': return 'renew';
    case 'unconfirmed': return 'unconfirmed';
    case 'ended': return 'ended';
    case 'network': return 'network';
    case 'other-session': return 'other-session';
    case 'two-step': return 'code';
    case 'two-step-setup': return 'setup';
    case 'new-password': return 'new-password';
    case 'two-step-unavailable': return 'unavailable';
    default: return null;
  }
}

/** These are shown on the first card, so they end any step in progress (a pending sign-in, the one-session question, renewing). */
export const endsSteps = (card: Card | null) => card === 'unconfirmed' || card === 'ended' || card === 'network';

/** Set when a signed-in request was refused because the password expired; the sign-in page then says why. */
export const PASSWORD_EXPIRED_FLAG = 'cmx.passwordExpired';

/** Remembers, for the sign-in page, that the password expired (the phone view and the web both go there to renew it). */
export function markPasswordExpired() {
  try { sessionStorage.setItem(PASSWORD_EXPIRED_FLAG, '1'); } catch { /* storage off: the server still asks at sign-in */ }
}

export const DEFAULT_SECURITY: SecuritySettings = {
  passwordMinLength: 8, passwordExpiryDays: 0, passwordHistory: 0, oneSessionPerUser: false, activityRetentionMonths: null,
};

const whole = (n: unknown): n is number => typeof n === 'number' && Number.isInteger(n);

/** The server's ranges, as message keys, so the page can say what's wrong before saving. */
export function securityProblems(s: SecuritySettings): Partial<Record<keyof SecuritySettings, string>> {
  const p: Partial<Record<keyof SecuritySettings, string>> = {};
  if (!whole(s.passwordMinLength) || s.passwordMinLength < 8 || s.passwordMinLength > 64) p.passwordMinLength = 'security.minLengthRange';
  if (!whole(s.passwordExpiryDays) || (s.passwordExpiryDays !== 0 && (s.passwordExpiryDays < 30 || s.passwordExpiryDays > 730))) p.passwordExpiryDays = 'security.expiryRange';
  if (!whole(s.passwordHistory) || s.passwordHistory < 0 || s.passwordHistory > 24) p.passwordHistory = 'security.historyRange';
  const r = s.activityRetentionMonths;
  if (r !== null && (!whole(r) || r < 12 || r > 120)) p.activityRetentionMonths = 'security.retentionRange';
  return p;
}
