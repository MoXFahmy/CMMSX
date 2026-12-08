import { Alert, Anchor, Button, Center, Checkbox, Paper, PasswordInput, Stack, Text, TextInput, Title, Group, Loader } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { LanguageSwitch } from '@/components/LanguageSwitch';
import { useEffect, useRef, useState } from 'react';
import { ApiError, post } from '@/api/client';
import { setLoaded } from '@/support';
import { appVersionLabel, fromNow, handleFormError, notifyError } from '@/components/utils';
import { PASSWORD_EXPIRED_FLAG, cardFor, endsSteps, signInStep } from './auth/signIn';
import { endedText, takeSessionEnded } from './settings/sessions';
import { hintOf, methodsOf, titleOf, usableMethods, type TwoStepMethod } from './auth/twoStep';
import { TwoStepForm } from './auth/TwoStepForm';
import { TwoStepSetupAtSignIn } from './auth/TwoStepSetup';
import { showTrustLink } from './trust/trust';
import { useTrustInfo } from './trust/useTrustInfo';
import { PasskeyButton, useAuthOptions, usePasskeysOffered } from './auth/PasskeyButton';

export function AuthFrame({ title, subtitle, children }: { title: string; subtitle: string; children: React.ReactNode }) {
  const { t } = useTranslation();
  const { data: trust } = useTrustInfo(); // the footer link to the public trust page shows only once the owner has published it (0.30.0)
  return (
    <Center mih="100vh" p="md" style={{ background: 'var(--cmx-canvas)' }}>
      <Stack w="100%" maw={420} gap="lg">
        <Group gap="sm" justify="center"><img src="/favicon.svg" width={40} height={40} alt="" /><Title order={2} fw={600}>{t('app.name')}</Title></Group>
        <Paper withBorder radius={6} p="xl" style={{ background: 'var(--cmx-panel)', borderColor: 'var(--cmx-line)' }}>
          <Stack gap={4} mb="lg"><Title order={3}>{title}</Title><Text c="dimmed" fz="sm">{subtitle}</Text></Stack>
          {children}
        </Paper>
        <Group justify="center"><LanguageSwitch saveToAccount={false} /></Group>
        {showTrustLink(trust) && <Text ta="center" fz="xs"><Anchor component={Link} to="/trust">{t('trust.link')}</Anchor></Text>}
        {/* The help pictures hide the version (data-help-mask, CAPTURE_CSS), so a release doesn't change the sign-in picture. */}
        <Text c="dimmed" fz="xs" ta="center" data-help-mask>{appVersionLabel(t)}</Text>
      </Stack>
    </Center>
  );
}

/** Whether this server lets visitors create a new organization (operators can switch it off). */
function useRegistrationOpen() {
  return useAuthOptions().data?.allowRegistration;
}

function useAfterLogin() {
  const qc = useQueryClient();
  // Re-fetching the profile switches the app to the signed-in routes; <AfterLogin> then honours ?next=.
  return async () => { await qc.invalidateQueries({ queryKey: ['me'] }); };
}

/** Whether a signed-in page sent the person here because their password expired (read once). */
function takeExpiredNotice(): boolean {
  try { const v = sessionStorage.getItem(PASSWORD_EXPIRED_FLAG) === '1'; sessionStorage.removeItem(PASSWORD_EXPIRED_FLAG); return v; } catch { return false; }
}

/** Asks for the confirmation link again (the server always answers ok, so nobody learns which addresses exist). */
export async function resendConfirmation(email: string): Promise<void> {
  await post('/auth/resend-confirmation', { email });
}

export type ConfirmResult = { ok: true } | { ok: false; invalid: boolean; message: string };

/** Spends the e-mailed token. A 400 means the link expired or was used; anything else (too many attempts, no signal) keeps the server's own words. */
export async function confirmToken(token: string): Promise<ConfirmResult> {
  try { await post('/auth/confirm-email', { token }); return { ok: true }; }
  catch (e) {
    const message = e instanceof Error ? e.message : String(e);
    return { ok: false, invalid: e instanceof ApiError && e.status === 400, message };
  }
}

/** "Send the link again", then "We sent a new link." Doesn't navigate; a refusal (too many attempts) shows as the usual toast. */
function ResendLink({ email }: { email: string }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState(false);
  const resend = async () => {
    setBusy(true);
    try { await resendConfirmation(email); setSent(true); } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Stack gap="xs">
      {sent && <Alert color="teal" variant="light">{t('auth.linkSent')}</Alert>}
      <Button variant="default" loading={busy} disabled={!email} onClick={resend} fullWidth>{t('auth.resendLink')}</Button>
    </Stack>
  );
}

/** After registering in an organization that must confirm its e-mail first: no sign-in yet, just where the link went. */
export function CheckEmailPanel({ email }: { email: string }) {
  const { t } = useTranslation();
  return (
    <AuthFrame title={t('auth.checkEmailTitle')} subtitle={email}>
      <Stack>
        <Text>{t('auth.checkEmailText', { email })}</Text>
        <ResendLink email={email} />
        <Text fz="sm" ta="center"><Anchor component={Link} to="/login">{t('auth.signIn')}</Anchor></Text>
      </Stack>
    </AuthFrame>
  );
}

/** The e-mailed link's page: spends the token once, signs the person in and goes home. */
export function ConfirmEmailPage() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const after = useAfterLogin();
  const navigate = useNavigate();
  const [failed, setFailed] = useState<string | null>(null);
  // React StrictMode runs effects twice in development; the token is single-use, so only the first run spends it.
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    if (!token) { setFailed(t('auth.linkInvalid')); return; }
    void confirmToken(token).then(async (r) => {
      if (r.ok) { await after(); navigate('/', { replace: true }); }
      else setFailed(r.invalid ? t('auth.linkInvalid') : r.message);
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  return (
    <AuthFrame title={t('auth.checkEmailTitle')} subtitle="">
      {failed === null ? (
        <Group justify="center" gap="sm"><Loader size="sm" /><Text>{t('auth.confirming')}</Text></Group>
      ) : (
        <Stack>
          <Alert color="red" variant="light">{failed}</Alert>
          <Text fz="sm" ta="center"><Anchor component={Link} to="/login">{t('auth.signIn')}</Anchor></Text>
        </Stack>
      )}
    </AuthFrame>
  );
}

type Credentials = { email: string; password: string; rememberMe: boolean };

/**
 * The steps after the password (0.30.0) that wait on the pending sign-in the server holds for 5 minutes (its cookie, never read here):
 * the code, setting up the authenticator app first, a new password chosen after the second step, and "no way to pass the second step on this
 * device". Each is a card of its own; a refusal that ends the sign-in (it ran out, too many tries) goes back to the password with the reason.
 */
type TicketStage =
  | { name: 'code'; methods: TwoStepMethod[]; message: string; error: string | null; hint: string | null }
  | { name: 'setup'; message: string }
  | { name: 'new-password'; message: string }
  | { name: 'unavailable'; message: string };

export function LoginPage() {
  const { t } = useTranslation();
  const after = useAfterLogin();
  const registrationOpen = useRegistrationOpen();
  const passkeys = usePasskeysOffered();
  // Signing in again starts a new page life: nothing from the last person's sign-in is carried (0.30.2).
  useEffect(() => { setLoaded(undefined); }, []);
  const [busy, setBusy] = useState(false);
  const [expired] = useState(takeExpiredNotice);
  // 0.30.0: an organization's session limit ended the sign-in (idle or maximum length).
  const [limitEnded] = useState(takeSessionEnded);
  // 0.25.0: a new password first (expired, or the organization's rules changed), or confirming another device's session.
  const [renew, setRenew] = useState<{ creds: Credentials; message: string } | null>(null);
  // `ticket`: the question came from a pending sign-in (a second step passed), so it is answered there; else the password is sent again.
  const [other, setOther] = useState<{ creds: Credentials; device: string; lastSeenAt?: string; ticket: boolean } | null>(null);
  // 0.29.0: the organization's e-mail isn't confirmed yet; no navigation, just a way to ask for the link again.
  const [unconfirmed, setUnconfirmed] = useState<string | null>(null);
  // The e-mail from the page where a password was just chosen (0.29.4).
  const [startParams] = useSearchParams();
  const presetEmail = startParams.get('email') ?? '';
  // 0.29.4: the organization's subscription has ended; the server's message, not "no permission".
  const [ended, setEnded] = useState<string | null>(null);
  // 0.30.0: the second step, and why the sign-in went back to the start (the server's own words).
  const [ticket, setTicket] = useState<TicketStage | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const form = useForm({ initialValues: { email: presetEmail, password: '', rememberMe: true } });
  // What was typed, kept for the steps that follow (the password itself is never kept past the password step).
  const [who, setWho] = useState<Credentials>({ email: presetEmail, password: '', rememberMe: true });
  const renewForm = useForm({
    initialValues: { newPassword: '', repeat: '' },
    validate: { repeat: (v, all) => (v === all.newPassword ? null : t('auth.passwordsDiffer')) },
  });
  const chooseForm = useForm({
    initialValues: { newPassword: '', repeat: '' },
    validate: { repeat: (v, all) => (v === all.newPassword ? null : t('auth.passwordsDiffer')) },
  });
  // Signing in for the technician view: "Keep me signed in" then lasts 30 days, like the Android app.
  const technician = new URLSearchParams(window.location.search).get('next')?.startsWith('/tech') ?? false;

  /** Back to the first card; `reason` is the server's own words for why. */
  const restart = (reason: string | null = null) => {
    setTicket(null); setOther(null); setRenew(null); setNotice(reason);
    chooseForm.reset();
  };

  /** What the server asked for next; true when it was handled here. `viaTicket`: the answer came from a pending sign-in or a passkey. */
  const next = (e: unknown, creds: Credentials, viaTicket = false): boolean => {
    if (!(e instanceof ApiError)) return false;
    const step = signInStep(e.status, e.body);
    const body = (e.body ?? {}) as { title?: string; device?: string; lastSeenAt?: string };
    const message = body.title ?? e.message; // a 403's own message is a fixed one; the title is the server's, in the reader's language
    setNotice(null);
    // The first card's own notices end any step in progress, so they can be seen.
    if (endsSteps(cardFor(step))) { setTicket(null); setOther(null); setRenew(null); }
    if (step === 'renew') { setRenew({ creds, message }); return true; }
    if (step === 'unconfirmed') { setUnconfirmed(message); return true; }
    if (step === 'ended') { setEnded(message); return true; }
    if (step === 'network') { setNotice(message); return true; } // this network isn't allowed for the person: the server's words
    if (step === 'other-session') { setRenew(null); setOther({ creds, device: body.device ?? '', lastSeenAt: body.lastSeenAt, ticket: viaTicket }); return true; }
    if (step === 'two-step') { setWho(creds); setRenew(null); setTicket({ name: 'code', methods: methodsOf(e.body), message, error: null, hint: null }); return true; }
    if (step === 'two-step-setup') { setWho(creds); setRenew(null); setTicket({ name: 'setup', message }); return true; }
    if (step === 'new-password') { setWho(creds); setRenew(null); chooseForm.reset(); setTicket({ name: 'new-password', message }); return true; }
    if (step === 'two-step-unavailable') { setWho(creds); setRenew(null); setTicket({ name: 'unavailable', message }); return true; }
    return false;
  };

  const signIn = async (creds: Credentials, endOtherSessions = false) => {
    setBusy(true);
    setUnconfirmed(null);
    setEnded(null);
    setNotice(null);
    try { await post('/auth/login', { ...creds, technician, endOtherSessions }); await after(); }
    catch (e) { if (!next(e, creds)) notifyError(e); }
    finally { setBusy(false); }
  };

  /** A step on the pending sign-in. Others go where the server says; a wrong code stays put; anything that ended the sign-in goes back to the start. */
  const onTicketRefusal = (e: unknown, stay?: (message: string, hint: string | null) => void) => {
    if (e instanceof ApiError && next(e, who, true)) return;
    // A wrong code, no connection, or a passkey prompt the person closed: try again here. Anything else ended the sign-in.
    const retry = !(e instanceof ApiError) || e.status === 400 || e.status === 0;
    if (retry && stay) { stay(titleOf(e), hintOf(e)); return; }
    restart(titleOf(e));
  };

  const ticketPost = async (path: string, body: unknown, stay?: (message: string, hint: string | null) => void) => {
    setBusy(true);
    try { await post(path, body); await after(); }
    catch (e) { onTicketRefusal(e, stay); }
    finally { setBusy(false); }
  };

  const submit = form.onSubmit((v) => { setWho(v); return signIn(v); });
  const submitRenew = renewForm.onSubmit(async (v) => {
    if (!renew) return;
    setBusy(true);
    try {
      await post('/auth/renew-password', { ...renew.creds, newPassword: v.newPassword, technician, endOtherSessions: false });
      await after();
    } catch (e) {
      // The new password is saved before the one-session question, so confirming signs in with it.
      // Every other next card too (0.30.0): the second step, setting up the authenticator (the new password is already saved by then),
      // a new password after the second step, no usable method here, the subscription having ended.
      // The password didn't need renewing after all (the rules changed meanwhile): back to the first card with the server's words, to sign in as usual.
      if (e instanceof ApiError && signInStep(e.status, e.body) === 'not-expired') { restart(titleOf(e)); return; }
      const answered = e instanceof ApiError && cardFor(signInStep(e.status, e.body)) !== null;
      if (!answered || !next(e, { ...renew.creds, password: v.newPassword })) handleFormError(renewForm, e);
    } finally { setBusy(false); }
  });
  const submitNewPassword = chooseForm.onSubmit(async (v) => {
    setBusy(true);
    try { await post('/auth/two-step/new-password', { password: v.newPassword }); await after(); }
    catch (e) {
      if (e instanceof ApiError && Object.keys(e.fieldErrors).length) chooseForm.setErrors({ newPassword: e.fieldErrors.password ?? Object.values(e.fieldErrors).join(' ') });
      else onTicketRefusal(e, (message) => chooseForm.setErrors({ newPassword: message }));
    } finally { setBusy(false); }
  });

  if (other) {
    const answer = () => (other.ticket ? ticketPost('/auth/two-step/finish', { endOtherSessions: true }) : signIn(other.creds, true));
    return (
      <AuthFrame title={t('auth.otherSessionTitle')} subtitle={t('auth.signInSubtitle')}>
        <Stack>
          <Text>{t('auth.otherSession', { device: other.device, when: fromNow(other.lastSeenAt) })}</Text>
          <Group grow>
            <Button variant="default" onClick={() => restart()}>{t('common.cancel')}</Button>
            <Button loading={busy} onClick={() => void answer()}>{t('auth.signInHere')}</Button>
          </Group>
        </Stack>
      </AuthFrame>
    );
  }

  // Nothing offered can be used here (a passkey-only person on the CloudFront address or in a browser without passkeys): say where it can.
  const usable = ticket?.name === 'code' ? usableMethods(ticket.methods, passkeys) : [];
  if (ticket?.name === 'code' && usable.length === 0) {
    return (
      <AuthFrame title={t('auth.twoStepTitle')} subtitle={who.email}>
        <Stack>
          <Alert color="red" variant="light" role="alert">{t('auth.noMethodHere')}</Alert>
          <Button variant="default" onClick={() => restart()} fullWidth>{t('auth.backToSignIn')}</Button>
        </Stack>
      </AuthFrame>
    );
  }

  if (ticket?.name === 'code') {
    const passkeyButton = usable.includes('passkey')
      ? <PasskeyButton email={who.email} rememberMe={who.rememberMe} technician={technician} label={t('auth.passkeyInstead')}
          onSignedIn={after} onProblem={(e) => onTicketRefusal(e, (message, hint) => setTicket({ ...ticket, error: message, hint }))} />
      : null;
    return (
      <AuthFrame title={t('auth.twoStepTitle')} subtitle={who.email}>
        <TwoStepForm methods={usable} busy={busy} error={ticket.error} hint={ticket.hint} intro={ticket.message} passkey={passkeyButton}
          onBack={() => restart()}
          onSubmit={(answer) => void ticketPost('/auth/two-step', answer, (message, hint) => setTicket({ ...ticket, error: message, hint }))} />
      </AuthFrame>
    );
  }

  if (ticket?.name === 'setup') {
    return (
      <AuthFrame title={t('auth.setupTitle')} subtitle={who.email}>
        <Stack>
          <Alert color="blue" variant="light">{ticket.message}</Alert>
          <TwoStepSetupAtSignIn onFinish={() => void ticketPost('/auth/two-step/finish', { endOtherSessions: false })} onEnded={(e) => onTicketRefusal(e)} />
          <Button type="button" variant="subtle" onClick={() => restart()}>{t('auth.backToSignIn')}</Button>
        </Stack>
      </AuthFrame>
    );
  }

  if (ticket?.name === 'new-password') {
    return (
      <AuthFrame title={t('auth.renewTitle')} subtitle={who.email}>
        <form onSubmit={submitNewPassword}>
          <Stack>
            <Alert color="yellow" variant="light">{ticket.message}</Alert>
            <PasswordInput label={t('auth.newPassword')} autoComplete="new-password" required autoFocus {...chooseForm.getInputProps('newPassword')} />
            <PasswordInput label={t('auth.repeatPassword')} autoComplete="new-password" required {...chooseForm.getInputProps('repeat')} />
            <Group grow>
              <Button variant="default" onClick={() => restart()}>{t('common.cancel')}</Button>
              <Button type="submit" loading={busy}>{t('auth.saveAndSignIn')}</Button>
            </Group>
          </Stack>
        </form>
      </AuthFrame>
    );
  }

  if (ticket?.name === 'unavailable') {
    return (
      <AuthFrame title={t('auth.twoStepTitle')} subtitle={who.email}>
        <Stack>
          <Alert color="red" variant="light" role="alert">{ticket.message}</Alert>
          <Button variant="default" onClick={() => restart()} fullWidth>{t('auth.backToSignIn')}</Button>
        </Stack>
      </AuthFrame>
    );
  }

  if (renew) {
    return (
      <AuthFrame title={t('auth.renewTitle')} subtitle={renew.creds.email}>
        <form onSubmit={submitRenew}>
          <Stack>
            <Alert color="yellow" variant="light">{renew.message}</Alert>
            <PasswordInput label={t('auth.newPassword')} autoComplete="new-password" required data-autofocus {...renewForm.getInputProps('newPassword')} />
            <PasswordInput label={t('auth.repeatPassword')} autoComplete="new-password" required {...renewForm.getInputProps('repeat')} />
            <Group grow>
              <Button variant="default" onClick={() => { setRenew(null); renewForm.reset(); }}>{t('common.cancel')}</Button>
              <Button type="submit" loading={busy}>{t('auth.saveAndSignIn')}</Button>
            </Group>
          </Stack>
        </form>
      </AuthFrame>
    );
  }

  return (
    <AuthFrame title={t('auth.signInTitle')} subtitle={t('auth.signInSubtitle')}>
      <form onSubmit={submit}>
        <Stack>
          {notice && <Alert color="red" variant="light" role="alert">{notice}</Alert>}
          {unconfirmed && <Stack gap="xs"><Alert color="yellow" variant="light">{t('auth.unconfirmed')}</Alert><ResendLink email={form.values.email} /></Stack>}
          {ended && <Alert color="red" variant="light">{ended}</Alert>}
          {presetEmail && <Alert color="teal" variant="light">{t('auth.passwordSaved')}</Alert>}
          {expired && <Alert color="yellow" variant="light">{t('auth.passwordExpiredNotice')}</Alert>}
          {limitEnded && <Alert color="yellow" variant="light">{endedText(t, limitEnded.kind, limitEnded.minutes)}</Alert>}
          <TextInput data-help="auth.login.email" label={t('auth.email')} type="email" autoComplete="username" required {...form.getInputProps('email')} />
          <PasswordInput data-help="auth.login.password" label={t('auth.password')} autoComplete="current-password" required {...form.getInputProps('password')} />
          <Anchor component={Link} to="/forgot-password" fz="sm" ta="end">{t('auth.forgotLink')}</Anchor>
          <Checkbox label={t('auth.rememberMe')} {...form.getInputProps('rememberMe', { type: 'checkbox' })} />
          <Button data-help="auth.login.submit" type="submit" loading={busy} fullWidth>{t('auth.signIn')}</Button>
          {passkeys && (
            <Stack gap={4}>
              <PasskeyButton email={form.values.email} rememberMe={form.values.rememberMe} technician={technician}
                onSignedIn={after} onProblem={(e) => { if (!next(e, { email: form.values.email, password: '', rememberMe: form.values.rememberMe }, true)) setNotice(titleOf(e)); }} />
              {!form.values.email.trim() && <Text fz="xs" c="dimmed" ta="center">{t('auth.passkeyNeedsEmail')}</Text>}
            </Stack>
          )}
          {registrationOpen && <Text fz="sm" ta="center">{t('auth.noAccount')} <Anchor component={Link} to="/register">{t('auth.createOrg')}</Anchor></Text>}
        </Stack>
      </form>
    </AuthFrame>
  );
}

export function RegisterPage() {
  const { t } = useTranslation();
  const after = useAfterLogin();
  const registrationOpen = useRegistrationOpen();
  const [busy, setBusy] = useState(false);
  const [checkEmail, setCheckEmail] = useState<string | null>(null);
  const form = useForm({ initialValues: { organizationName: '', fullName: '', email: '', password: '' } });
  const submit = form.onSubmit(async (v) => {
    setBusy(true);
    try {
      const r = await post<{ ok: boolean; confirm?: boolean }>('/auth/register', v);
      if (r?.confirm) setCheckEmail(v.email); else await after();
    } catch (e) { handleFormError(form, e); } finally { setBusy(false); }
  });
  if (checkEmail) return <CheckEmailPanel email={checkEmail} />;
  return (
    <AuthFrame title={t('auth.registerTitle')} subtitle={t('auth.registerSubtitle')}>
      {registrationOpen === false ? (
        <Stack>
          <Alert color="gray">{t('auth.registrationClosed')}</Alert>
          <Text fz="sm" ta="center">{t('auth.haveAccount')} <Anchor component={Link} to="/login">{t('auth.signIn')}</Anchor></Text>
        </Stack>
      ) : (
      <form onSubmit={submit}>
        <Stack>
          <TextInput label={t('auth.organizationName')} required {...form.getInputProps('organizationName')} />
          <TextInput label={t('auth.fullName')} autoComplete="name" required {...form.getInputProps('fullName')} />
          <TextInput label={t('auth.email')} type="email" autoComplete="username" required {...form.getInputProps('email')} />
          <PasswordInput label={t('auth.password')} autoComplete="new-password" required description={t('auth.passwordRule')} {...form.getInputProps('password')} />
          <Button type="submit" loading={busy} fullWidth>{t('auth.register')}</Button>
          <Text fz="sm" ta="center">{t('auth.haveAccount')} <Anchor component={Link} to="/login">{t('auth.signIn')}</Anchor></Text>
        </Stack>
      </form>
      )}
    </AuthFrame>
  );
}
