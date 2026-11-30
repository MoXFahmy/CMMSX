import { Alert, Anchor, Button, Group, Loader, PasswordInput, Stack, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { ApiError, post } from '@/api/client';
import { notifyError } from '@/components/utils';
import { AuthFrame } from './AuthPages';

/** What the page behind an e-mailed link shows before the person chooses a password (`POST /auth/password-link`). */
export type PasswordLink = { purpose: 'Invite' | 'Reset'; fullName: string; email: string; organization: string; minLength: number };

export type LinkCheck = { ok: true; link: PasswordLink } | { ok: false; message: string };

/** Looks the link up without spending it (so React's double effect in development does no harm). A bad link says so in the server's words. */
export async function checkPasswordLink(token: string): Promise<LinkCheck> {
  try { return { ok: true, link: await post<PasswordLink>('/auth/password-link', { token }) }; }
  catch (e) { return { ok: false, message: e instanceof Error ? e.message : String(e) }; }
}

export type SetResult = { ok: true; email: string } | { ok: false; message: string; expired: boolean };

/**
 * Spends the link with the chosen password. A weak password comes back as the server's words (the organization's rules) and the link
 * still works; a 400 without field errors means the link itself is gone (used, expired, or the person was changed meanwhile).
 */
export async function setPassword(token: string, password: string): Promise<SetResult> {
  try { return { ok: true, email: (await post<{ email: string }>('/auth/set-password', { token, password })).email }; }
  catch (e) {
    if (e instanceof ApiError && e.fieldErrors.password) return { ok: false, message: e.fieldErrors.password, expired: false };
    return { ok: false, message: e instanceof Error ? e.message : String(e), expired: e instanceof ApiError && e.status === 400 };
  }
}

/** The sign-in page with the e-mail filled in, once the password is chosen. */
export const loginAfterSetPassword = (email: string): string => `/login?email=${encodeURIComponent(email)}`;

/** Asks for a reset link. The server always answers ok, so nobody learns which addresses have accounts. */
export async function requestPasswordReset(email: string): Promise<void> {
  await post('/auth/forgot-password', { email: email.trim() });
}

/** The password choice for a valid link: the person's name, the organization, and the rules. */
export function SetPasswordForm({ link, busy, error, onSubmit }: { link: PasswordLink; busy: boolean; error: string | null; onSubmit: (password: string) => void }) {
  const { t } = useTranslation();
  const form = useForm({
    initialValues: { password: '', repeat: '' },
    validate: { repeat: (v, all) => (v === all.password ? null : t('auth.passwordsDiffer')) },
  });
  const invite = link.purpose === 'Invite';
  return (
    <AuthFrame title={invite ? t('auth.setPasswordWelcome', { name: link.fullName }) : t('auth.renewTitle')}
      subtitle={invite ? t('auth.setPasswordInvite', { organization: link.organization }) : t('auth.setPasswordReset', { email: link.email })}>
      <form onSubmit={form.onSubmit((v) => onSubmit(v.password))}>
        <Stack>
          {invite && <Text fz="sm" c="dimmed">{link.email} · {link.organization}</Text>}
          <PasswordInput label={t('auth.newPassword')} autoComplete="new-password" required data-autofocus description={t('auth.passwordRuleMin', { min: link.minLength })}
            {...form.getInputProps('password')} error={error ?? form.errors.password} />
          <PasswordInput label={t('auth.repeatPassword')} autoComplete="new-password" required {...form.getInputProps('repeat')} />
          <Button type="submit" loading={busy} fullWidth>{t('auth.savePassword')}</Button>
        </Stack>
      </form>
    </AuthFrame>
  );
}

/** The page an invitation or reset e-mail opens. Works without a session. */
export function SetPasswordPage() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const navigate = useNavigate();
  const [link, setLink] = useState<PasswordLink | null>(null);
  const [gone, setGone] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    if (!token) { setGone(t('auth.linkInvalid')); return; }
    void checkPasswordLink(token).then((r) => { if (r.ok) setLink(r.link); else setGone(r.message); });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (link) {
    const submit = async (password: string) => {
      setBusy(true); setError(null);
      const r = await setPassword(token, password);
      setBusy(false);
      if (r.ok) navigate(loginAfterSetPassword(r.email), { replace: true });
      else if (r.expired) { setLink(null); setGone(r.message); }
      else setError(r.message);
    };
    return <SetPasswordForm link={link} busy={busy} error={error} onSubmit={(p) => void submit(p)} />;
  }
  return (
    <AuthFrame title={t('auth.renewTitle')} subtitle="">
      {gone === null ? (
        <Group justify="center" gap="sm"><Loader size="sm" /><Text>{t('auth.checkingLink')}</Text></Group>
      ) : (
        <Stack>
          <Alert color="red" variant="light">{gone}</Alert>
          <Text fz="sm" c="dimmed">{t('auth.linkInvalidHelp')}</Text>
          <Text fz="sm" ta="center"><Anchor component={Link} to="/login">{t('auth.backToSignIn')}</Anchor></Text>
        </Stack>
      )}
    </AuthFrame>
  );
}

/** What the person sees after asking for a link: the same whether or not the address has an account. */
export function ForgotDone({ email }: { email: string }) {
  const { t } = useTranslation();
  return (
    <AuthFrame title={t('auth.forgotTitle')} subtitle="">
      <Stack>
        <Alert color="teal" variant="light">{t('auth.forgotDone', { email })}</Alert>
        <Text fz="sm" c="dimmed">{t('auth.forgotDoneHint')}</Text>
        <Text fz="sm" ta="center"><Anchor component={Link} to="/login">{t('auth.backToSignIn')}</Anchor></Text>
      </Stack>
    </AuthFrame>
  );
}

/** "Forgot password?": asks for the e-mail address and sends the link. Works without a session. */
export function ForgotPasswordPage() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  const [busy, setBusy] = useState(false);
  const [sentTo, setSentTo] = useState<string | null>(null);
  const form = useForm({ initialValues: { email: params.get('email') ?? '' } });
  if (sentTo !== null) return <ForgotDone email={sentTo} />;
  const submit = form.onSubmit(async (v) => {
    setBusy(true);
    try { await requestPasswordReset(v.email); setSentTo(v.email.trim()); }
    catch (e) { notifyError(e); } // too many attempts, or no signal: the server's own words
    finally { setBusy(false); }
  });
  return (
    <AuthFrame title={t('auth.forgotTitle')} subtitle={t('auth.forgotSubtitle')}>
      <form onSubmit={submit}>
        <Stack>
          <TextInput label={t('auth.email')} type="email" autoComplete="username" required data-autofocus {...form.getInputProps('email')} />
          <Button type="submit" loading={busy} fullWidth>{t('auth.sendResetLink')}</Button>
          <Text fz="sm" ta="center"><Anchor component={Link} to="/login">{t('auth.backToSignIn')}</Anchor></Text>
        </Stack>
      </form>
    </AuthFrame>
  );
}
