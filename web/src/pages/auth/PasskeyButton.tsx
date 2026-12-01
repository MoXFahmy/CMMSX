import { useState } from 'react';
import { Button } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { IconFingerprint } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import { passkeysOffered } from './twoStep';
import { credentialToJson, passkeyDeclined, toRequestOptions, webAuthnAvailable, type RequestOptionsJson } from './webauthn';

/** What `/auth/options` says about this server (anyone may ask): whether visitors can register, and the site's own host (passkeys are tied to it). */
export type AuthOptions = { allowRegistration: boolean; publicHost?: string | null };

export function useAuthOptions() {
  return useQuery({ queryKey: ['auth-options'], queryFn: () => get<AuthOptions>('/auth/options'), staleTime: Infinity });
}

/** Whether to offer passkeys here: the web only (never the Android app), a browser that has them, and the public host. */
export function usePasskeysOffered(): boolean {
  const { data } = useAuthOptions();
  return passkeysOffered(navigator.userAgent, window.location.hostname, data?.publicHost ?? null, webAuthnAvailable());
}

/**
 * "Sign in with a passkey" (0.30.0): after the e-mail is typed, the browser asks for a fingerprint, face or PIN, and the answer goes to the
 * server, which signs in or asks for what comes next. <paramref name="onSignedIn"/> after a session; <paramref name="onProblem"/> for anything
 * else (a refusal from the server, or the person closing the prompt as a plain error).
 */
export function PasskeyButton({ email, rememberMe, technician, label, variant = 'default', onSignedIn, onProblem }: {
  email: string; rememberMe: boolean; technician: boolean; label?: string; variant?: 'default' | 'subtle'; onSignedIn: () => void | Promise<void>; onProblem: (e: unknown) => void;
}) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const offered = usePasskeysOffered();
  if (!offered) return null;
  const run = async () => {
    setBusy(true);
    try {
      const options = await post<RequestOptionsJson>('/auth/passkey/options', { email: email.trim() });
      let cred: Credential | null;
      try { cred = await navigator.credentials.get({ publicKey: toRequestOptions(options) }); }
      catch (e) { if (passkeyDeclined(e)) { onProblem(new Error(t('auth.passkeyCancelled'))); return; } throw e; }
      if (!cred) { onProblem(new Error(t('auth.passkeyCancelled'))); return; }
      await post('/auth/passkey', { credentialJson: JSON.stringify(credentialToJson(cred as PublicKeyCredential)), rememberMe, technician });
      await onSignedIn();
    } catch (e) { onProblem(e); }
    finally { setBusy(false); }
  };
  return (
    <Button type="button" variant={variant} fullWidth loading={busy} disabled={!email.trim()} leftSection={<IconFingerprint size={18} />} onClick={() => void run()}>
      {label ?? t('auth.passkeyButton')}
    </Button>
  );
}
