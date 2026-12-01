import { useState, type FormEvent, type ReactNode } from 'react';
import { Alert, Anchor, Button, Stack, Text, TextInput } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { normaliseCode, type TwoStepMethod } from './twoStep';

/** What the person sent: an authenticator code or a recovery code. */
export type SecondStepAnswer = { code: string } | { recoveryCode: string };

/**
 * The second step of signing in (0.30.0), on the same card as the password: a code box with a "Use a recovery code" switch. A wrong code is
 * shown with the server's own words (and its note about the phone's clock, when it sends one). <paramref name="passkey"/> is the button for a
 * passkey, on the web only.
 */
export function TwoStepForm({ methods, busy, error, hint, intro, passkey, onSubmit, onBack }: {
  methods: TwoStepMethod[]; busy: boolean; error?: string | null; hint?: string | null; intro?: string; passkey?: ReactNode;
  onSubmit: (answer: SecondStepAnswer) => void; onBack: () => void;
}) {
  const { t } = useTranslation();
  const hasCode = methods.includes('authenticator');
  const hasRecovery = methods.includes('recovery');
  const [recovery, setRecovery] = useState(!hasCode && hasRecovery);
  const [value, setValue] = useState('');
  const typing = hasCode || hasRecovery;
  const ready = recovery ? value.replace(/[-\s]/g, '').length >= 8 : value.length === 6;
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!ready || busy) return;
    onSubmit(recovery ? { recoveryCode: value.trim() } : { code: value });
  };
  const switchTo = (toRecovery: boolean) => { setRecovery(toRecovery); setValue(''); };
  return (
    <form onSubmit={submit}>
      <Stack>
        {intro && <Text fz="sm">{intro}</Text>}
        {error && (
          <Alert color="red" variant="light" role="alert">
            <Text fz="sm">{error}</Text>
            {hint && <Text fz="sm" mt={4}>{hint}</Text>}
          </Alert>
        )}
        {typing && (recovery ? (
          <TextInput label={t('auth.recoveryLabel')} description={t('auth.recoveryHint')} autoComplete="off" autoCapitalize="characters" autoCorrect="off" spellCheck={false} required autoFocus
            value={value} onChange={(e) => setValue(e.currentTarget.value.slice(0, 20))} dir="ltr" styles={{ input: { textAlign: 'center', letterSpacing: '0.15em' } }} />
        ) : (
          <TextInput label={t('auth.codeLabel')} description={t('auth.codeHint')} inputMode="numeric" autoComplete="one-time-code" maxLength={7} required autoFocus
            value={value} onChange={(e) => setValue(normaliseCode(e.currentTarget.value))} dir="ltr" styles={{ input: { textAlign: 'center', letterSpacing: '0.3em' } }} />
        ))}
        {typing && <Button type="submit" loading={busy} disabled={!ready} fullWidth>{t('auth.verify')}</Button>}
        {hasCode && hasRecovery && (
          <Anchor component="button" type="button" fz="sm" ta="center" onClick={() => switchTo(!recovery)}>
            {recovery ? t('auth.useAuthenticator') : t('auth.useRecovery')}
          </Anchor>
        )}
        {passkey}
        <Button type="button" variant="subtle" onClick={onBack}>{t('auth.backToSignIn')}</Button>
      </Stack>
    </form>
  );
}
