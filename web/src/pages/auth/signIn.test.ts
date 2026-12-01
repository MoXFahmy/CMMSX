import { describe, expect, it } from 'vitest';
import { DEFAULT_SECURITY, cardFor, endsSteps, securityProblems, signInStep } from './signIn';

describe('sign-in answers (0.25.0)', () => {
  it('signInStep maps each answer', () => {
    expect(signInStep(200, {})).toBe('done');
    expect(signInStep(403, { code: 'password-expired' })).toBe('renew');
    expect(signInStep(403, { code: 'password-rules' })).toBe('renew');
    expect(signInStep(409, { code: 'other-session' })).toBe('other-session');
    expect(signInStep(401, {})).toBe('error');
    expect(signInStep(403, {})).toBe('error');
    expect(signInStep(409, null)).toBe('error');
  });

  it('signInStep maps the two-step answers (0.30.0)', () => {
    expect(signInStep(403, { code: 'two-step', methods: ['authenticator'] })).toBe('two-step');
    expect(signInStep(403, { code: 'two-step-setup' })).toBe('two-step-setup');
    expect(signInStep(403, { code: 'two-step-unavailable' })).toBe('two-step-unavailable');
    expect(signInStep(403, { code: 'new-password' })).toBe('new-password');
    // An administrator's reset is renewed with the old password, like an expired one.
    expect(signInStep(403, { code: 'password-reset-by-admin' })).toBe('renew');
    expect(signInStep(403, { code: 'email-unconfirmed' })).toBe('unconfirmed');
    expect(signInStep(403, { code: 'subscription-ended' })).toBe('ended');
    // The renewal page for a password that hasn't expired (0.25.0-2): not a card of its own, the page goes back to signing in.
    expect(signInStep(403, { code: 'password-not-expired' })).toBe('not-expired');
    expect(cardFor('not-expired')).toBeNull();
    expect(signInStep(400, { code: 'password-not-expired' })).toBe('error');
    // Only a 403 carries these: the same word in another status is an error.
    expect(signInStep(401, { code: 'two-step' })).toBe('error');
    expect(signInStep(400, { code: 'new-password' })).toBe('error');
  });

  it('every next answer leads to a card, whichever step it came from (renewing included)', () => {
    const card = (code: string, status = 403) => cardFor(signInStep(status, { code }));
    expect(card('two-step-setup')).toBe('setup'); // renew-password saved the new password, then asks for the setup
    expect(card('two-step')).toBe('code');
    expect(card('new-password')).toBe('new-password');
    expect(card('two-step-unavailable')).toBe('unavailable');
    expect(card('subscription-ended')).toBe('ended');
    expect(card('email-unconfirmed')).toBe('unconfirmed');
    expect(card('other-session', 409)).toBe('other-session');
    expect(card('nothing')).toBeNull();
    expect(cardFor('done')).toBeNull();
  });

  it('a network refusal is the first card\'s notice, from the password and from renewing (0.30.0)', () => {
    // The server says 403 { code: "network", title } at /auth/login and /auth/renew-password: its title, not "no permission".
    expect(signInStep(403, { code: 'network', title: 'Not from this network' })).toBe('network');
    expect(cardFor(signInStep(403, { code: 'network' }))).toBe('network');
    expect(endsSteps(cardFor(signInStep(403, { code: 'network' })))).toBe(true);
    expect(signInStep(401, { code: 'network' })).toBe('error');
  });

  it('the first card\'s notices end the steps in progress', () => {
    expect(endsSteps('ended')).toBe(true);
    expect(endsSteps('unconfirmed')).toBe(true);
    expect(endsSteps('code')).toBe(false);
    expect(endsSteps(null)).toBe(false);
  });

  it('securityProblems checks the ranges', () => {
    expect(securityProblems(DEFAULT_SECURITY)).toEqual({});
    const p = securityProblems({ ...DEFAULT_SECURITY, passwordMinLength: 7, passwordExpiryDays: 10 });
    expect(p.passwordMinLength).toBe('security.minLengthRange');
    expect(p.passwordExpiryDays).toBe('security.expiryRange');
    expect(securityProblems({ ...DEFAULT_SECURITY, passwordHistory: 25 }).passwordHistory).toBe('security.historyRange');
    expect(securityProblems({ ...DEFAULT_SECURITY, activityRetentionMonths: 6 }).activityRetentionMonths).toBe('security.retentionRange');
    expect(securityProblems({ ...DEFAULT_SECURITY, passwordMinLength: 64, passwordExpiryDays: 730, passwordHistory: 24, activityRetentionMonths: 120 })).toEqual({});
    expect(securityProblems({ ...DEFAULT_SECURITY, passwordExpiryDays: 0, activityRetentionMonths: null })).toEqual({});
  });
});
