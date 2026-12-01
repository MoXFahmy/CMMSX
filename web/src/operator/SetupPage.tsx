import { Alert, Button, Checkbox, Code, Group, Loader, PasswordInput, SimpleGrid, Stack, Text, TextInput } from '@mantine/core';
import QRCode from 'qrcode';
import { useEffect, useState, type FormEvent } from 'react';
import { useNavigate, useSearchParams } from 'react-router';
import { SETUP_LINK_DEAD, errorText, operatorApi } from './api';
import { OperatorFrame } from './OperatorFrame';

const MIN = 12;
const MAX = 128;

/** What is wrong with a chosen password, in the console's words (the server enforces the same 12 to 128 characters). */
export function passwordProblem(password: string): string | null {
  if (password.length < MIN) return `Use at least ${MIN} characters.`;
  if (password.length > MAX) return `Use at most ${MAX} characters.`;
  return null;
}

/** Step 1: choose a password. */
export function PasswordStep({ email, fullName, busy, error, onSubmit }: { email: string; fullName: string; busy: boolean; error: string | null; onSubmit: (password: string) => void }) {
  const [password, setPassword] = useState('');
  const [repeat, setRepeat] = useState('');
  const [touched, setTouched] = useState(false);
  const problem = passwordProblem(password) ?? (password === repeat ? null : 'The two passwords differ.');
  const submit = (e: FormEvent) => { e.preventDefault(); setTouched(true); if (!problem) onSubmit(password); };
  return (
    <OperatorFrame title={`Welcome, ${fullName}`} subtitle="Choose a password, then set up your authenticator app.">
      <form onSubmit={submit}>
        <Stack>
          <Text fz="sm" c="dimmed">{email}</Text>
          <PasswordInput label="New password" autoComplete="new-password" required autoFocus description={`${MIN} to ${MAX} characters.`}
            value={password} onChange={(e) => setPassword(e.currentTarget.value)} error={(touched && problem) || error || undefined} />
          <PasswordInput label="Repeat password" autoComplete="new-password" required value={repeat} onChange={(e) => setRepeat(e.currentTarget.value)} />
          <Button type="submit" loading={busy} fullWidth>Continue</Button>
        </Stack>
      </form>
    </OperatorFrame>
  );
}

/** Step 2: scan the QR code (or type the secret) and confirm with the first code. */
export function ScanStep({ qr, secret, busy, error, onSubmit }: { qr: string | null; secret: string; busy: boolean; error: string | null; onSubmit: (code: string) => void }) {
  const [code, setCode] = useState('');
  return (
    <OperatorFrame title="Set up your authenticator" subtitle="Scan this code with an authenticator app, then enter the 6-digit code it shows.">
      <form onSubmit={(e) => { e.preventDefault(); onSubmit(code.trim()); }}>
        <Stack>
          {error && <Alert color="red" role="alert">{error}</Alert>}
          <Group justify="center">{qr ? <img src={qr} width={200} height={200} alt="QR code for your authenticator app" /> : <Loader size="sm" />}</Group>
          <Text fz="sm" c="dimmed">Can't scan? Enter this key in your app instead:</Text>
          <Code block fz="sm" style={{ wordBreak: 'break-all' }}>{secret}</Code>
          <TextInput label="Authenticator code" autoComplete="one-time-code" inputMode="numeric" maxLength={6} pattern="[0-9]{6}" required autoFocus
            value={code} onChange={(e) => setCode(e.currentTarget.value.replace(/\D/g, ''))} />
          <Button type="submit" loading={busy} fullWidth>Confirm</Button>
        </Stack>
      </form>
    </OperatorFrame>
  );
}

/** The ten recovery codes in a grid with a Copy button; used when they are first made and when an operator makes new ones. */
export function RecoveryCodeList({ codes }: { codes: string[] }) {
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    try { await navigator.clipboard.writeText(codes.join('\n')); setCopied(true); } catch { /* the codes are on screen to copy by hand */ }
  };
  return (
    <Stack>
      <SimpleGrid cols={2} spacing="xs">{codes.map((c) => <Code key={c} fz="sm" ta="center">{c}</Code>)}</SimpleGrid>
      <Button variant="default" onClick={copy}>{copied ? 'Copied' : 'Copy'}</Button>
    </Stack>
  );
}

/** Step 3: the recovery codes, shown once. Continue waits for "I've saved these". */
export function RecoveryCodesStep({ codes, saved, onSaved, onContinue }: { codes: string[]; saved: boolean; onSaved: (saved: boolean) => void; onContinue: () => void }) {
  return (
    <OperatorFrame title="Save your recovery codes" subtitle="Each code works once if you lose your authenticator app. They are shown only now.">
      <Stack>
        <RecoveryCodeList codes={codes} />
        <Checkbox label="I've saved these" checked={saved} onChange={(e) => onSaved(e.currentTarget.checked)} />
        <Button disabled={!saved} onClick={onContinue} fullWidth>Continue</Button>
      </Stack>
    </OperatorFrame>
  );
}

type Stage = { name: 'checking' } | { name: 'invalid'; message: string } | { name: 'password' } | { name: 'scan' } | { name: 'codes'; codes: string[] };

/** The page an operator's setup e-mail opens (`/operator/setup?token=`). Nothing here is kept in browser storage. */
export function SetupPage() {
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const [token] = useState(() => params.get('token') ?? ''); // kept in memory only; the address is cleaned once the codes are shown
  const [stage, setStage] = useState<Stage>({ name: 'checking' });
  const [who, setWho] = useState({ email: '', fullName: '' });
  const [secret, setSecret] = useState({ text: '', qr: null as string | null });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    if (!token) { setStage({ name: 'invalid', message: SETUP_LINK_DEAD }); return; }
    let live = true;
    operatorApi<{ email: string; fullName: string }>('/auth/setup/check', { method: 'POST', json: { token } })
      .then((r) => { if (live) { setWho(r); setStage({ name: 'password' }); } })
      .catch((e) => { if (live) setStage({ name: 'invalid', message: errorText(e) }); });
    return () => { live = false; };
  }, [token]);

  const choosePassword = async (password: string) => {
    setBusy(true); setError(null);
    try {
      const r = await operatorApi<{ secret: string; uri: string }>('/auth/setup', { method: 'POST', json: { token, password } });
      setSecret({ text: r.secret, qr: await QRCode.toDataURL(r.uri, { margin: 1, width: 200, errorCorrectionLevel: 'M' }) });
      setStage({ name: 'scan' });
    } catch (e) { setError(errorText(e)); }
    finally { setBusy(false); }
  };

  const confirm = async (code: string) => {
    setBusy(true); setError(null);
    try {
      const r = await operatorApi<{ recoveryCodes: string[] }>('/auth/setup/confirm', { method: 'POST', json: { token, code } });
      setSecret({ text: '', qr: null }); // the secret is not needed any more
      navigate('/operator/setup', { replace: true }); // Back must not show the token
      setStage({ name: 'codes', codes: r.recoveryCodes });
    } catch (e) {
      const message = errorText(e);
      if (message === SETUP_LINK_DEAD) setStage({ name: 'invalid', message }); else setError(message);
    } finally { setBusy(false); }
  };

  switch (stage.name) {
    case 'checking': return <OperatorFrame title="Checking your link"><Loader size="sm" /></OperatorFrame>;
    case 'invalid': return <OperatorFrame title="This link can't be used" subtitle={stage.message}><Text fz="sm">Ask an owner to send you a new setup link.</Text></OperatorFrame>;
    case 'password': return <PasswordStep email={who.email} fullName={who.fullName} busy={busy} error={error} onSubmit={choosePassword} />;
    case 'scan': return <ScanStep qr={secret.qr} secret={secret.text} busy={busy} error={error} onSubmit={confirm} />;
    case 'codes': return <RecoveryCodesStep codes={stage.codes} saved={saved} onSaved={setSaved} onContinue={() => navigate('/operator/sign-in', { replace: true })} />;
  }
}
