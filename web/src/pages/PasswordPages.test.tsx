import { beforeEach, describe, expect, it, vi } from 'vitest';
import { renderHtml } from '@/test/render';

const post = vi.fn();
vi.mock('@/api/client', async (orig) => ({ ...(await orig<typeof import('@/api/client')>()), post: (...a: unknown[]) => post(...a), get: vi.fn() }));

import { ApiError } from '@/api/client';
import { ForgotDone, SetPasswordForm, checkPasswordLink, loginAfterSetPassword, requestPasswordReset, setPassword } from './PasswordPages';
import { signInStep } from './auth/signIn';

beforeEach(() => { post.mockReset(); });

const invite = { purpose: 'Invite' as const, fullName: 'Ali Hassan', email: 'ali@example.com', organization: 'Delta Foods', minLength: 10 };

describe('set-password page (0.29.4)', () => {
  it('greets the invited person by name, names the organization and states the rules', () => {
    const html = renderHtml(<SetPasswordForm link={invite} busy={false} error={null} onSubmit={() => {}} />);
    expect(html).toContain('Welcome, Ali Hassan');
    expect(html).toContain('Delta Foods');
    expect(html).toContain('ali@example.com');
    expect(html).toContain('10+ characters');
  });

  it('a reset link says so instead of welcoming', () => {
    const html = renderHtml(<SetPasswordForm link={{ ...invite, purpose: 'Reset' }} busy={false} error={null} onSubmit={() => {}} />);
    expect(html).toContain('Choose a new password');
    expect(html).not.toContain('Welcome');
  });

  it('looks the link up with its token', async () => {
    post.mockResolvedValue(invite);
    expect(await checkPasswordLink('tok')).toEqual({ ok: true, link: invite });
    expect(post).toHaveBeenCalledWith('/auth/password-link', { token: 'tok' });
  });

  it('a bad link shows the server\'s own message', async () => {
    post.mockRejectedValue(new ApiError(400, 'This link has expired or was already used.'));
    expect(await checkPasswordLink('tok')).toEqual({ ok: false, message: 'This link has expired or was already used.' });
  });

  it('posts the token with the password and hands back the e-mail for sign-in', async () => {
    post.mockResolvedValue({ email: 'ali@example.com' });
    expect(await setPassword('tok', 'Str0ng-Passw0rd')).toEqual({ ok: true, email: 'ali@example.com' });
    expect(post).toHaveBeenCalledWith('/auth/set-password', { token: 'tok', password: 'Str0ng-Passw0rd' });
  });

  it('a weak password comes back as the server\'s words on the password field', async () => {
    post.mockRejectedValue(new ApiError(400, 'Validation failed', { password: 'Passwords must have a digit.' }));
    expect(await setPassword('tok', 'weak')).toEqual({ ok: false, message: 'Passwords must have a digit.', expired: false });
  });

  it('a link spent in the meantime says the link is gone, not that the password is weak', async () => {
    post.mockRejectedValue(new ApiError(400, 'This link has expired or was already used.'));
    expect(await setPassword('tok', 'Str0ng-Passw0rd')).toEqual({ ok: false, message: 'This link has expired or was already used.', expired: true });
  });

  it('goes to the sign-in page with the e-mail filled in', () => {
    expect(loginAfterSetPassword('ali+ops@example.com')).toBe('/login?email=ali%2Bops%40example.com');
  });
});

describe('forgot-password page (0.29.4)', () => {
  it('asks for the address and posts it', async () => {
    post.mockResolvedValue({ ok: true });
    await requestPasswordReset(' ali@example.com ');
    expect(post).toHaveBeenCalledWith('/auth/forgot-password', { email: 'ali@example.com' });
  });

  it('confirmation page words it as "if" the address has an account, never claiming one exists', () => {
    const html = renderHtml(<ForgotDone email="nobody@example.com" />);
    expect(html).toContain('If nobody@example.com has an account, we sent a link to choose a new password.');
    expect(html).toContain('valid for 1 hour');
  });
});

describe('sign-in answers (0.29.4)', () => {
  it('a suspended organization\'s sign-in is its own step, so the server\'s message is shown rather than "no permission"', () => {
    expect(signInStep(403, { code: 'subscription-ended', title: 'This organization\'s CMX subscription has ended. Contact CWorks.' })).toBe('ended');
    expect(signInStep(403, {})).toBe('error');
  });
});
