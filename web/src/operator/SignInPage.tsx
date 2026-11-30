import { Alert, Anchor, Button, PasswordInput, Stack, Text, TextInput } from '@mantine/core';
import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router';
import { operatorApi, errorText } from './api';
import { OperatorFrame } from './OperatorFrame';

type Step = 'password' | 'code';

/** The console's sign-in: e-mail and password, then the authenticator's 6-digit code (or a recovery code). */
export function SignInPage() {
  const navigate = useNavigate();
  const [step, setStep] = useState<Step>('password');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [useRecovery, setUseRecovery] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const backToPassword = (message: string | null) => { setStep('password'); setPassword(''); setCode(''); setUseRecovery(false); setError(message); };

  const submitPassword = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true); setError(null);
    try { await operatorApi('/auth/sign-in', { method: 'POST', json: { email: email.trim(), password } }); setStep('code'); setPassword(''); }
    catch (x) { setError(errorText(x)); }
    finally { setBusy(false); }
  };

  const submitCode = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      const value = code.trim();
      await operatorApi('/auth/code', { method: 'POST', json: useRecovery ? { recoveryCode: value } : { code: value } });
      navigate('/operator', { replace: true });
    } catch (x) {
      const message = errorText(x);
      // The pending step has expired or was refused: back to the password.
      if (/timed out/i.test(message)) backToPassword(message); else { setError(message); setCode(''); }
    } finally { setBusy(false); }
  };

  if (step === 'password') {
    return (
      <OperatorFrame title="Sign in" subtitle="CWorks staff only.">
        <form onSubmit={submitPassword}>
          <Stack>
            {error && <Alert color="red" role="alert">{error}</Alert>}
            <TextInput label="E-mail" type="email" autoComplete="username" required data-autofocus value={email} onChange={(e) => setEmail(e.currentTarget.value)} />
            <PasswordInput label="Password" autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.currentTarget.value)} />
            <Button type="submit" loading={busy} fullWidth>Continue</Button>
          </Stack>
        </form>
      </OperatorFrame>
    );
  }
  return (
    <OperatorFrame title={useRecovery ? 'Use a recovery code' : 'Enter your code'}
      subtitle={useRecovery ? 'Each recovery code works once.' : 'The 6-digit code from your authenticator app.'}>
      <form onSubmit={submitCode}>
        <Stack>
          {error && <Alert color="red" role="alert">{error}</Alert>}
          {useRecovery
            ? <TextInput label="Recovery code" autoComplete="off" required data-autofocus value={code} onChange={(e) => setCode(e.currentTarget.value)} />
            : <TextInput label="Authenticator code" autoComplete="one-time-code" inputMode="numeric" maxLength={6} pattern="[0-9]{6}" required data-autofocus
                value={code} onChange={(e) => setCode(e.currentTarget.value.replace(/\D/g, ''))} />}
          <Button type="submit" loading={busy} fullWidth>Sign in</Button>
          <Text fz="sm" ta="center">
            <Anchor component="button" type="button" onClick={() => { setUseRecovery(!useRecovery); setCode(''); setError(null); }}>
              {useRecovery ? 'Use my authenticator code instead' : 'Use a recovery code instead'}
            </Anchor>
          </Text>
          <Text fz="sm" ta="center"><Anchor component="button" type="button" onClick={() => backToPassword(null)}>Start over</Anchor></Text>
        </Stack>
      </form>
    </OperatorFrame>
  );
}
