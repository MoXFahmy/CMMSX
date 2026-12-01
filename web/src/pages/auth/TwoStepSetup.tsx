import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Alert, Anchor, Button, Checkbox, Code, Group, Loader, SimpleGrid, Stack, Text, TextInput } from '@mantine/core';
import QRCode from 'qrcode';
import { useTranslation } from 'react-i18next';
import { ApiError, post } from '@/api/client';
import { codesFile, codesFileName, isPhone, normaliseCode, otpauthHref, titleOf } from './twoStep';

/** What the server gives for a new authenticator secret: nothing is saved until the first code is confirmed. */
export type SetupData = { setupToken: string; secret: string; uri: string };

/** The secret in groups of four, easier to type from the screen. */
const groupedSecret = (secret: string) => secret.replace(/\s+/g, '').replace(/(.{4})(?=.)/g, '$1 ');

/** Ten recovery codes, shown once, with Copy and Download (.txt). */
export function RecoveryCodes({ codes, orgName = '' }: { codes: string[]; orgName?: string }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    try { await navigator.clipboard.writeText(codes.join('\n')); setCopied(true); } catch { /* the codes are on screen to copy by hand */ }
  };
  const download = () => {
    const text = codesFile(codes, orgName, { title: t('twoStepSetup.fileTitle'), note: t('twoStepSetup.fileNote') });
    const url = URL.createObjectURL(new Blob(['﻿', text], { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url; a.download = codesFileName();
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  return (
    <Stack gap="sm">
      <SimpleGrid cols={{ base: 1, xs: 2 }} spacing="xs" data-testid="recovery-codes">
        {codes.map((c) => <Code key={c} fz="md" ta="center" dir="ltr">{c}</Code>)}
      </SimpleGrid>
      <Group grow>
        <Button variant="default" onClick={() => void copy()}>{copied ? t('twoStepSetup.copied') : t('twoStepSetup.copy')}</Button>
        <Button variant="default" onClick={download}>{t('twoStepSetup.download')}</Button>
      </Group>
    </Stack>
  );
}

/** "Save your recovery codes": shown once; Continue waits for "I've saved these". */
function CodesStep({ codes, orgName, onDone }: { codes: string[]; orgName?: string; onDone: () => void }) {
  const { t } = useTranslation();
  const [saved, setSaved] = useState(false);
  return (
    <Stack>
      <div>
        <Text fw={600}>{t('twoStepSetup.codesTitle')}</Text>
        <Text fz="sm" c="dimmed">{t('twoStepSetup.codesIntro')}</Text>
      </div>
      <RecoveryCodes codes={codes} orgName={orgName} />
      <Checkbox label={t('twoStepSetup.saved')} checked={saved} onChange={(e) => setSaved(e.currentTarget.checked)} />
      <Button disabled={!saved} onClick={onDone} fullWidth>{t('twoStepSetup.continue')}</Button>
    </Stack>
  );
}

/**
 * Set up the authenticator app (0.30.0): the QR code, the secret as text, on a phone a link that opens the app (a phone can't scan its own
 * screen), and the first code to confirm. When the server then gives recovery codes they are shown once. Used by My account and at sign-in.
 * <paramref name="confirm"/> answers the recovery codes (null when the person already had some); a 401 or 429 from it ends the sign-in and goes to
 * <paramref name="onFatal"/>.
 */
export function TwoStepSetup({ setup, confirm, onDone, onRestart, onFatal, orgName, onCodes }: {
  setup: SetupData; confirm: (code: string) => Promise<string[] | null>; onDone: () => void; onRestart?: () => void; onFatal?: (e: ApiError) => void; orgName?: string;
  /** The recovery codes are on screen (shown once): a window around this should not be closed by accident. */
  onCodes?: () => void;
}) {
  const { t } = useTranslation();
  const [qr, setQr] = useState<string | null>(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);
  useEffect(() => {
    let live = true;
    setQr(null);
    QRCode.toDataURL(setup.uri, { margin: 1, width: 200, errorCorrectionLevel: 'M' }).then((u) => { if (live) setQr(u); }).catch(() => { /* the secret below still works */ });
    return () => { live = false; };
  }, [setup.uri]);
  const phoneLink = isPhone(navigator.userAgent) ? otpauthHref(setup.uri) : null;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (code.length !== 6 || busy) return;
    setBusy(true); setError(null);
    try {
      const made = await confirm(code);
      if (made && made.length) { setCodes(made); onCodes?.(); } else onDone();
    } catch (err) {
      if (err instanceof ApiError && (err.status === 401 || err.status === 429) && onFatal) onFatal(err);
      else { setError(titleOf(err)); setCode(''); }
    } finally { setBusy(false); }
  };

  if (codes) return <CodesStep codes={codes} orgName={orgName} onDone={onDone} />;
  return (
    <form onSubmit={(e) => void submit(e)}>
      <Stack>
        <Text fz="sm">{t('twoStepSetup.scan')}</Text>
        {error && <Alert color="red" variant="light" role="alert">{error}</Alert>}
        <Group justify="center">{qr ? <img src={qr} width={200} height={200} alt={t('twoStepSetup.qrAlt')} style={{ maxWidth: '100%', height: 'auto' }} /> : <Loader size="sm" />}</Group>
        {phoneLink && <Button component="a" href={phoneLink} variant="light" fullWidth>{t('twoStepSetup.openApp')}</Button>}
        <Text fz="sm" c="dimmed">{t('twoStepSetup.cantScan')}</Text>
        <Code block fz="sm" dir="ltr" style={{ wordBreak: 'break-all', userSelect: 'all' }}>{groupedSecret(setup.secret)}</Code>
        <TextInput label={t('twoStepSetup.codeLabel')} description={t('twoStepSetup.codeHint')} inputMode="numeric" autoComplete="one-time-code" maxLength={7} required
          value={code} onChange={(e) => setCode(normaliseCode(e.currentTarget.value))} dir="ltr" styles={{ input: { textAlign: 'center', letterSpacing: '0.3em' } }} />
        <Button type="submit" loading={busy} disabled={code.length !== 6} fullWidth>{t('twoStepSetup.confirm')}</Button>
        {onRestart && <Anchor component="button" type="button" fz="sm" onClick={onRestart}>{t('twoStepSetup.startAgain')}</Anchor>}
      </Stack>
    </form>
  );
}

/**
 * The same setup in the middle of signing in (a person whose organization requires two-step and who has no authenticator yet): the secret
 * comes from the pending sign-in, and after the codes <paramref name="onFinish"/> asks the server for the session. A refusal of the start
 * (the sign-in ran out, too many tries) goes to <paramref name="onEnded"/>.
 */
export function TwoStepSetupAtSignIn({ onFinish, onEnded }: { onFinish: () => void; onEnded: (e: unknown) => void }) {
  const { t } = useTranslation();
  const [setup, setSetup] = useState<SetupData | null>(null);
  const [round, setRound] = useState(0);
  const lastRound = useRef(-1);
  useEffect(() => {
    if (lastRound.current === round) return; // StrictMode runs effects twice in development: one start per round
    lastRound.current = round;
    setSetup(null);
    post<SetupData>('/auth/two-step/setup/start').then(setSetup).catch(onEnded);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [round]);
  if (!setup) return <Group justify="center" gap="sm"><Loader size="sm" /><Text>{t('twoStepSetup.preparing')}</Text></Group>;
  return (
    <TwoStepSetup setup={setup} onDone={onFinish} onRestart={() => setRound((r) => r + 1)} onFatal={onEnded}
      confirm={async (code) => (await post<{ recoveryCodes: string[] | null }>('/auth/two-step/setup/confirm', { setupToken: setup.setupToken, code })).recoveryCodes} />
  );
}
