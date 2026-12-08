import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Alert, Badge, Button, Card, Checkbox, Group, Loader, Modal, PasswordInput, Stack, Text, TextInput, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { IconFingerprint } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { del, get, post, put } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { fmtDateTime, notifySuccess } from '@/components/utils';
import { RecoveryCodes, TwoStepSetup, type SetupData } from '../auth/TwoStepSetup';
import { usePasskeysOffered } from '../auth/PasskeyButton';
import { proofOf, titleOf } from '../auth/twoStep';
import { passkeyDeclined } from '../auth/webauthn';
import { addPasskey, startAuthenticator } from './steps';

type Passkey = { id: string; name: string; createdAt: string };
type MyTwoStep = { enabled: boolean; required: boolean; authenticator: boolean; recoveryCodesLeft: number; passkeys: Passkey[] };

const BASE = '/auth/me/two-step';
const QUERY = ['my-two-step'];

function useMyTwoStep() {
  return useQuery({ queryKey: QUERY, queryFn: () => get<MyTwoStep>(BASE + '/') });
}

/** After a change here: the list, and the app's own copy of "two-step is on" (the reminder and the menu read it). */
function useRefreshAfterChange() {
  const qc = useQueryClient();
  const { refresh } = useAuth();
  return async () => { await qc.invalidateQueries({ queryKey: QUERY }); await refresh(); };
}

/**
 * The proof the server asks for before a sensitive change (a current code or an unused recovery code). Left empty, the server accepts a
 * sign-in that passed a second step in the last 15 minutes; when it refuses for lack of proof, its own words are shown and a code goes here.
 */
function ProofField({ state, value, onChange }: { state: MyTwoStep; value: string; onChange: (v: string) => void }) {
  const { t } = useTranslation();
  if (!state.enabled) return null;
  const canType = state.authenticator || state.recoveryCodesLeft > 0;
  if (!canType) return <Text fz="sm" c="dimmed">{t('myTwoStep.proofPasskeyOnly')}</Text>;
  return (
    <TextInput label={t('myTwoStep.proofLabel')} description={t('myTwoStep.proofHint')} autoComplete="off" autoCapitalize="characters" spellCheck={false}
      value={value} onChange={(e) => onChange(e.currentTarget.value.slice(0, 20))} dir="ltr" styles={{ input: { textAlign: 'center', letterSpacing: '0.15em' } }} />
  );
}

/** A modal that runs one action and shows the server's own words when it refuses. */
function ActionModal({ opened, onClose, title, children, submitLabel, color, onSubmit, canSubmit = true }: {
  opened: boolean; onClose: () => void; title: string; children: ReactNode; submitLabel: string; color?: string;
  onSubmit: () => Promise<void>; canSubmit?: boolean;
}) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (opened) setError(null); }, [opened]);
  const run = async () => {
    if (busy) return;
    setBusy(true); setError(null);
    try { await onSubmit(); } catch (e) { setError(titleOf(e)); } finally { setBusy(false); }
  };
  return (
    <Modal opened={opened} onClose={onClose} title={title} size="md" centered>
      <form onSubmit={(e) => { e.preventDefault(); void run(); }}>
        <Stack>
          {children}
          {error && <Alert color="red" variant="light" role="alert">{error}</Alert>}
          <Group justify="flex-end">
            <Button variant="default" type="button" onClick={onClose}>{t('common.cancel')}</Button>
            <Button type="submit" color={color} loading={busy} disabled={!canSubmit}>{submitLabel}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}

// ---------------- The authenticator app ----------------

function AuthenticatorModal({ state, opened, onClose }: { state: MyTwoStep; opened: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const changed = useRefreshAfterChange();
  const [proof, setProof] = useState('');
  const [setup, setSetup] = useState<SetupData | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [codesShown, setCodesShown] = useState(false);
  const auto = useRef(false);
  // What the window opened as (V1). Confirming changes the person's state while the window is open, and while it closes, but its title and
  // body stay the ones it opened with ("Set up the authenticator app", not "Replace…") until it closes; each opening starts afresh.
  const [openedAs, setOpenedAs] = useState(state);
  const [wasOpened, setWasOpened] = useState(false);
  if (opened !== wasOpened) {
    setWasOpened(opened);
    if (opened) { setOpenedAs(state); setSetup(null); setProof(''); setError(null); setCodesShown(false); }
  }

  const start = async () => {
    setLoading(true); setError(null);
    try { setSetup(await startAuthenticator<SetupData>(BASE, proof, { post }, () => setProof(''))); }
    catch (e) { setError(titleOf(e)); }
    finally { setLoading(false); }
  };
  // Nothing to prove yet (two-step is off): the secret is made as soon as the window opens.
  useEffect(() => {
    if (!opened) { auto.current = false; return; }
    if (!state.enabled && !auto.current) { auto.current = true; void start(); }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [opened]);

  const done = async () => { notifySuccess(t('myTwoStep.authenticatorOn')); await changed(); onClose(); };
  return (
    // Once the recovery codes are on screen the window stays until they are saved: they are shown only once.
    <Modal opened={opened} onClose={onClose} title={openedAs.authenticator ? t('myTwoStep.replaceAuthenticator') : t('myTwoStep.setUpAuthenticator')} size="md" centered
      closeOnClickOutside={!codesShown} closeOnEscape={!codesShown} withCloseButton={!codesShown}>
      {setup ? (
        <TwoStepSetup setup={setup} orgName={me?.tenant.name} onCodes={() => { setCodesShown(true); void changed(); }} onDone={() => void done()} onRestart={() => { setSetup(null); if (!state.enabled) void start(); }}
          confirm={async (code) => (await post<{ recoveryCodes: string[] | null }>(BASE + '/authenticator/confirm', { setupToken: setup.setupToken, code })).recoveryCodes} />
      ) : openedAs.enabled ? (
        <form onSubmit={(e) => { e.preventDefault(); void start(); }}>
          <Stack>
            {openedAs.authenticator && <Text fz="sm">{t('myTwoStep.replaceHint')}</Text>}
            <ProofField state={state} value={proof} onChange={setProof} />
            {error && <Alert color="red" variant="light" role="alert">{error}</Alert>}
            <Group justify="flex-end">
              <Button variant="default" type="button" onClick={onClose}>{t('common.cancel')}</Button>
              <Button type="submit" loading={loading}>{t('twoStepSetup.continue')}</Button>
            </Group>
          </Stack>
        </form>
      ) : (
        <Stack>
          {error && <Alert color="red" variant="light" role="alert">{error}</Alert>}
          {loading && <Group justify="center" gap="sm"><Loader size="sm" /><Text>{t('twoStepSetup.preparing')}</Text></Group>}
          {error && <Button onClick={() => void start()}>{t('twoStepSetup.startAgain')}</Button>}
        </Stack>
      )}
    </Modal>
  );
}

// ---------------- Recovery codes ----------------

function NewCodesModal({ state, opened, onClose }: { state: MyTwoStep; opened: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const changed = useRefreshAfterChange();
  const [proof, setProof] = useState('');
  const [codes, setCodes] = useState<string[] | null>(null);
  const [saved, setSaved] = useState(false);
  useEffect(() => { if (!opened) { setProof(''); setCodes(null); setSaved(false); } }, [opened]);
  const close = async () => { await changed(); onClose(); };
  if (codes) {
    return (
      <Modal opened={opened} onClose={() => { if (saved) void close(); }} closeOnClickOutside={false} closeOnEscape={saved} withCloseButton={saved} title={t('twoStepSetup.codesTitle')} centered>
        <Stack>
          <Text fz="sm" c="dimmed">{t('myTwoStep.newCodesIntro')}</Text>
          <RecoveryCodes codes={codes} orgName={me?.tenant.name} />
          <Checkbox label={t('twoStepSetup.saved')} checked={saved} onChange={(e) => setSaved(e.currentTarget.checked)} />
          <Button disabled={!saved} onClick={() => void close()}>{t('twoStepSetup.continue')}</Button>
        </Stack>
      </Modal>
    );
  }
  return (
    <ActionModal opened={opened} onClose={onClose} title={t('myTwoStep.makeNewCodes')} submitLabel={t('myTwoStep.makeNewCodes')}
      onSubmit={async () => { setCodes((await post<{ recoveryCodes: string[] }>(BASE + '/recovery-codes', proofOf(proof, 'codeOnly'))).recoveryCodes); }}>
      <Text fz="sm">{t('myTwoStep.newCodesWarning')}</Text>
      <ProofField state={state} value={proof} onChange={setProof} />
    </ActionModal>
  );
}

// ---------------- Passkeys ----------------

function AddPasskeyModal({ state, opened, onClose }: { state: MyTwoStep; opened: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const changed = useRefreshAfterChange();
  const [name, setName] = useState('');
  const [password, setPassword] = useState('');
  const [proof, setProof] = useState('');
  useEffect(() => { if (!opened) { setName(''); setPassword(''); setProof(''); } }, [opened]);
  const add = async () => {
    const clean = await addPasskey({ name, password, proof, nameRule: t('myTwoStep.passkeyNameRule'), declined: t('myTwoStep.passkeyDeclined') },
      { post, create: (publicKey) => navigator.credentials.create({ publicKey }), isDeclined: passkeyDeclined }, () => setProof(''));
    notifySuccess(t('myTwoStep.passkeyAdded', { name: clean }));
    await changed();
    onClose();
  };
  return (
    <ActionModal opened={opened} onClose={onClose} title={t('myTwoStep.addPasskey')} submitLabel={t('myTwoStep.addPasskey')} canSubmit={!!name.trim() && !!password} onSubmit={add}>
      <Text fz="sm">{t('myTwoStep.addPasskeyHint')}</Text>
      <TextInput label={t('myTwoStep.passkeyName')} description={t('myTwoStep.passkeyNameHint')} maxLength={60} required value={name} onChange={(e) => setName(e.currentTarget.value)} />
      <PasswordInput label={t('auth.currentPassword')} autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.currentTarget.value)} />
      <ProofField state={state} value={proof} onChange={setProof} />
    </ActionModal>
  );
}

function RenamePasskeyModal({ passkey, onClose }: { passkey: Passkey | null; onClose: () => void }) {
  const { t } = useTranslation();
  const changed = useRefreshAfterChange();
  const [name, setName] = useState('');
  useEffect(() => { setName(passkey?.name ?? ''); }, [passkey]);
  return (
    <ActionModal opened={!!passkey} onClose={onClose} title={t('myTwoStep.renamePasskey')} submitLabel={t('common.save')} canSubmit={!!name.trim()}
      onSubmit={async () => { await put(`/auth/me/passkeys/${encodeURIComponent(passkey!.id)}`, { name: name.trim() }); await changed(); onClose(); }}>
      <TextInput label={t('myTwoStep.passkeyName')} maxLength={60} required data-autofocus value={name} onChange={(e) => setName(e.currentTarget.value)} />
    </ActionModal>
  );
}

function RemovePasskeyModal({ state, passkey, onClose }: { state: MyTwoStep; passkey: Passkey | null; onClose: () => void }) {
  const { t } = useTranslation();
  const changed = useRefreshAfterChange();
  const [password, setPassword] = useState('');
  const [proof, setProof] = useState('');
  useEffect(() => { setPassword(''); setProof(''); }, [passkey]);
  // Removing the last way to sign in with a second step turns two-step off (R30): then it needs what turning it off needs (R38).
  const turnsOff = state.passkeys.length === 1 && !state.authenticator && state.recoveryCodesLeft === 0;
  return (
    <ActionModal opened={!!passkey} onClose={onClose} title={t('myTwoStep.removePasskey')} submitLabel={t('myTwoStep.remove')} color="red" canSubmit={!turnsOff || !!password}
      onSubmit={async () => {
        const path = `/auth/me/passkeys/${encodeURIComponent(passkey!.id)}`;
        if (turnsOff) await post(`${path}/remove`, { password, ...proofOf(proof) }); else await del(path);
        notifySuccess(t('myTwoStep.passkeyRemoved', { name: passkey!.name }));
        await changed();
        onClose();
      }}>
      <Text fz="sm">{t('myTwoStep.removePasskeyHint', { name: passkey?.name ?? '' })}</Text>
      {turnsOff && (
        <>
          <Alert color="yellow" variant="light">{t('myTwoStep.lastPasskeyWarning')}</Alert>
          <PasswordInput label={t('auth.currentPassword')} autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.currentTarget.value)} />
          <ProofField state={state} value={proof} onChange={setProof} />
        </>
      )}
    </ActionModal>
  );
}

// ---------------- Turning two-step off ----------------

function TurnOffModal({ state, opened, onClose }: { state: MyTwoStep; opened: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const changed = useRefreshAfterChange();
  const [password, setPassword] = useState('');
  const [proof, setProof] = useState('');
  useEffect(() => { if (!opened) { setPassword(''); setProof(''); } }, [opened]);
  return (
    <ActionModal opened={opened} onClose={onClose} title={t('myTwoStep.turnOffTitle')} submitLabel={t('myTwoStep.turnOff')} color="red" canSubmit={!!password}
      onSubmit={async () => {
        await post(BASE + '/off', { password, ...proofOf(proof, 'codeOnly') });
        notifySuccess(t('myTwoStep.turnedOff'));
        await changed();
        onClose();
      }}>
      <Text fz="sm">{t('myTwoStep.turnOffHint')}</Text>
      <PasswordInput label={t('auth.currentPassword')} autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.currentTarget.value)} />
      <ProofField state={state} value={proof} onChange={setProof} />
    </ActionModal>
  );
}

// ---------------- The page ----------------

type Dialog = 'authenticator' | 'codes' | 'addPasskey' | 'turnOff' | null;

/** My account › Two-step sign-in (0.30.0): the authenticator app, recovery codes, passkeys (web only), and turning it off. The Android app shows the same page. */
export function AccountTwoStepPage() {
  const { t } = useTranslation();
  const { data: state, isLoading, error } = useMyTwoStep();
  const passkeysOffered = usePasskeysOffered();
  const [dialog, setDialog] = useState<Dialog>(null);
  const [renaming, setRenaming] = useState<Passkey | null>(null);
  const [removing, setRemoving] = useState<Passkey | null>(null);
  const close = () => setDialog(null);

  if (isLoading) return <Group justify="center" mt="xl"><Loader /></Group>;
  if (!state) return <Alert color="red" role="alert">{titleOf(error)}</Alert>;

  return (
    <Stack maw={720} gap="md">
      <PageHeader title={t('twoStep.title')} subtitle={t('myTwoStep.subtitle')}
        badge={<Badge color={state.enabled ? 'teal' : 'gray'} variant="light">{state.enabled ? t('myTwoStep.on') : t('myTwoStep.off')}</Badge>} />
      {state.required && !state.authenticator && <Alert color="yellow" variant="light">{t('myTwoStep.requiredNotSetUp')}</Alert>}
      {state.required && state.authenticator && <Alert color="blue" variant="light">{t('myTwoStep.required')}</Alert>}

      <Card withBorder><Stack gap="sm">
        <Group justify="space-between" wrap="wrap" align="flex-start" gap="sm">
          <div style={{ minWidth: 0, flex: '1 1 240px' }}>
            <Title order={5}>{t('myTwoStep.authenticatorTitle')}</Title>
            <Text fz="sm" c="dimmed">{state.authenticator ? t('myTwoStep.authenticatorOnHint') : t('myTwoStep.authenticatorOffHint')}</Text>
          </div>
          <Button data-help="account.two-step.start" variant={state.authenticator ? 'default' : 'filled'} onClick={() => setDialog('authenticator')}>
            {state.authenticator ? t('myTwoStep.replaceAuthenticator') : t('myTwoStep.setUpAuthenticator')}
          </Button>
        </Group>
      </Stack></Card>

      {state.authenticator && (
        <Card withBorder><Stack gap="sm">
          <Group justify="space-between" wrap="wrap" align="flex-start" gap="sm">
            <div style={{ minWidth: 0, flex: '1 1 240px' }}>
              <Title order={5}>{t('myTwoStep.codesTitle')}</Title>
              <Text fz="sm" c="dimmed">{t('myTwoStep.codesLeft', { count: state.recoveryCodesLeft })}</Text>
            </div>
            <Button data-help="account.two-step.new-codes" variant="default" onClick={() => setDialog('codes')}>{t('myTwoStep.makeNewCodes')}</Button>
          </Group>
          {state.recoveryCodesLeft <= 2 && <Alert color="yellow" variant="light">{t('myTwoStep.fewCodes')}</Alert>}
        </Stack></Card>
      )}

      {(passkeysOffered || state.passkeys.length > 0) && (
        <Card withBorder><Stack gap="sm">
          <Group justify="space-between" wrap="wrap" align="flex-start" gap="sm">
            <div style={{ minWidth: 0, flex: '1 1 240px' }}>
              <Title order={5}>{t('myTwoStep.passkeysTitle')}</Title>
              <Text fz="sm" c="dimmed">{t('myTwoStep.passkeysHint')}</Text>
            </div>
            {passkeysOffered && <Button data-help="account.two-step.passkey" variant="default" leftSection={<IconFingerprint size={16} />} onClick={() => setDialog('addPasskey')}>{t('myTwoStep.addPasskey')}</Button>}
          </Group>
          {!passkeysOffered && <Alert color="gray" variant="light">{t('myTwoStep.passkeysWebOnly')}</Alert>}
          {state.passkeys.length === 0 && <Text fz="sm" c="dimmed">{t('myTwoStep.noPasskeys')}</Text>}
          {state.passkeys.map((p) => (
            <Group key={p.id} justify="space-between" wrap="wrap" gap="xs">
              <div style={{ minWidth: 0, flex: '1 1 160px' }}>
                <Text fw={600} fz="sm" style={{ overflowWrap: 'anywhere' }}>{p.name}</Text>
                <Text fz="xs" c="dimmed">{t('myTwoStep.passkeyAddedOn', { when: fmtDateTime(p.createdAt) })}</Text>
              </div>
              {passkeysOffered && (
                <Group gap="xs" wrap="nowrap">
                  <Button size="xs" variant="default" onClick={() => setRenaming(p)}>{t('myTwoStep.rename')}</Button>
                  <Button size="xs" variant="light" color="red" onClick={() => setRemoving(p)}>{t('myTwoStep.remove')}</Button>
                </Group>
              )}
            </Group>
          ))}
        </Stack></Card>
      )}

      {state.enabled && (
        <Card withBorder><Stack gap="sm">
          <Group justify="space-between" wrap="wrap" align="flex-start" gap="sm">
            <div style={{ minWidth: 0, flex: '1 1 240px' }}>
              <Title order={5}>{t('myTwoStep.turnOffTitle')}</Title>
              <Text fz="sm" c="dimmed">{state.required ? t('myTwoStep.turnOffRequired') : t('myTwoStep.turnOffHint')}</Text>
            </div>
            {!state.required && <Button variant="light" color="red" onClick={() => setDialog('turnOff')}>{t('myTwoStep.turnOff')}</Button>}
          </Group>
        </Stack></Card>
      )}

      <AuthenticatorModal state={state} opened={dialog === 'authenticator'} onClose={close} />
      <NewCodesModal state={state} opened={dialog === 'codes'} onClose={close} />
      <AddPasskeyModal state={state} opened={dialog === 'addPasskey'} onClose={close} />
      <RenamePasskeyModal passkey={renaming} onClose={() => setRenaming(null)} />
      <RemovePasskeyModal state={state} passkey={removing} onClose={() => setRemoving(null)} />
      <TurnOffModal state={state} opened={dialog === 'turnOff'} onClose={close} />
    </Stack>
  );
}
