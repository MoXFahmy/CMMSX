import { Alert, Button, Group, NativeSelect, PasswordInput, SimpleGrid, Stack, Text, TextInput } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { operatorApi } from './api';
import { CLIENTS_KEY, type ClientRow } from './clients';
import {
  PASSWORD_SAVED, StopShadowFirst, atOf, dataImportPath, dateOf, submitLink, testLine,
  type DataImportView, type LegacyLinkView, type LinkForm,
} from './dataImport';
import { ConfirmModal, done } from './ui';

/** Runs one action; resolves true when it worked, false when it failed (the failure has already been shown). */
type Act = (name: string, run: () => Promise<unknown>, ok?: string) => Promise<boolean>;

/** The latest test of the link, with its facts (the server's version, the database) for an Owner, or the fixed words of why it failed. */
function LastTest({ link, tz }: { link: LegacyLinkView; tz: string }) {
  const t = link.lastTest;
  if (!t) return <Text fz="sm" c="dimmed">Not tested yet.</Text>;
  return (
    <Stack gap={4}>
      <Text fz="sm">Last test: {testLine(t, tz)}</Text>
      {t.status === 'Failed' && t.error && <Alert color="red" role="alert" p="xs">{t.error}</Alert>}
    </Stack>
  );
}

/**
 * The link's details, typed fresh each time. Nothing here is ever filled from the server (it holds no copy to send), the password field is
 * always empty, and no value is logged. A new save asks for a new check of the link.
 */
function LinkFormCard({ clientId, saved, shadow, disabled, act }: { clientId: string; saved: boolean; shadow: boolean; disabled: boolean; act: Act }) {
  const [form, setForm] = useState<LinkForm>({ server: '', port: '1433', database: '', login: '', password: '' });
  const [problem, setProblem] = useState<string | null>(null);
  const set = (k: keyof LinkForm) => (e: React.ChangeEvent<HTMLInputElement>) => setForm((f) => ({ ...f, [k]: e.currentTarget.value }));
  const save = async () => {
    const r = await submitLink(form, (body) => act('link-save', () => operatorApi(dataImportPath(clientId, '/link'), { method: 'PUT', json: body }), 'The live link is saved. Test it, then check the data.'));
    setProblem(r.problem);
    setForm(r.form);
  };
  return (
    <Stack gap="xs">
      <SimpleGrid cols={{ base: 1, sm: 2, lg: 5 }} spacing="xs">
        <TextInput label="Server" size="xs" autoComplete="off" value={form.server} onChange={set('server')} disabled={disabled} />
        <TextInput label="Port" size="xs" inputMode="numeric" autoComplete="off" value={form.port} onChange={set('port')} disabled={disabled} />
        <TextInput label="Database" size="xs" autoComplete="off" value={form.database} onChange={set('database')} disabled={disabled} />
        <TextInput label="Login" size="xs" autoComplete="off" value={form.login} onChange={set('login')} disabled={disabled} />
        <PasswordInput label="Password" size="xs" autoComplete="new-password" description={saved ? PASSWORD_SAVED : undefined} value={form.password} onChange={set('password')} disabled={disabled} />
      </SimpleGrid>
      {problem && <Text c="red" fz="sm" role="alert">{problem}</Text>}
      <Group gap="xs"><Button size="compact-sm" variant="default" onClick={() => void save()} disabled={disabled}>Save</Button>{shadow && <Text fz="sm" c="dimmed" role="status">Shadow sync uses the saved link from the next sync. To use another server or database, stop shadow sync first.</Text>}</Group>
    </Stack>
  );
}

/** The question asked before a practice copy uses another client's link (M14-7): both clients by name, and that its own link goes when it has one. */
export const shareQuestion = (clientName: string, otherName: string, hasOwn: boolean): string =>
  `${clientName} will use the live link of ${otherName}.${hasOwn ? ` The link saved for ${clientName} is deleted.` : ''} Continue?`;

/** The confirm for Use this link: nothing is sent until it is confirmed. */
export function UseLinkConfirm({ opened, onClose, clientName, otherName, hasOwn, onConfirm }: {
  opened: boolean; onClose: () => void; clientName: string; otherName: string; hasOwn: boolean; onConfirm: () => Promise<unknown>;
}) {
  return (
    <ConfirmModal opened={opened} onClose={onClose} title={hasOwn ? `Replace ${clientName}'s own link` : `Use the link of ${otherName}`}
      confirmLabel="Use that link" color={hasOwn ? 'red' : 'blue'} onConfirm={onConfirm}>
      {shareQuestion(clientName, otherName, hasOwn)}
    </ConfirmModal>
  );
}

/** A practice copy uses another client's link: it has no form of its own (D4). Use this link always asks first, naming both clients. */
function UseLinkOf({ clientId, clientName, hasOwn, disabled, onChanged }: { clientId: string; clientName: string; hasOwn: boolean; disabled: boolean; onChanged: () => Promise<unknown> }) {
  const q = useQuery({ queryKey: CLIENTS_KEY, queryFn: () => operatorApi<ClientRow[]>('/clients') });
  const [from, setFrom] = useState('');
  const [asking, setAsking] = useState(false);
  const others = (q.data ?? []).filter((c) => c.id !== clientId).sort((a, b) => a.name.localeCompare(b.name));
  const otherName = others.find((c) => c.id === from)?.name ?? '';
  return (
    <Group gap="xs" align="flex-end" wrap="wrap">
      <NativeSelect label="Use the link of" size="xs" w={260} value={from} onChange={(e) => setFrom(e.currentTarget.value)} disabled={disabled}
        data={[{ value: '', label: 'Choose a client' }, ...others.map((c) => ({ value: c.id, label: c.name }))]} />
      <Button size="compact-sm" variant="default" disabled={disabled || !from} onClick={() => setAsking(true)}>Use this link</Button>
      <UseLinkConfirm opened={asking} onClose={() => setAsking(false)} clientName={clientName} otherName={otherName} hasOwn={hasOwn}
        onConfirm={async () => {
          await operatorApi(dataImportPath(clientId, '/link/shared'), { method: 'PUT', json: { fromClientId: from } });
          await onChanged();
          done('This practice copy now uses that link. Check the data next.');
        }} />
    </Group>
  );
}

/**
 * The Live link part of the Data import section (0.45.0). An Owner has the form, Test link and Remove (a practice copy picks another client's
 * link instead of a form); Support is told only that a link is saved and when it was last used: no details, no test facts, no buttons.
 */
export function LiveLinkPart({ clientId, clientName, view, owner, practice, disabled, busy, act, onChanged }: {
  clientId: string; clientName: string; view: Pick<DataImportView, 'link' | 'shadow' | 'nightTimeZone'>; owner: boolean; practice: boolean;
  /** True while a check, import or sync is waiting or running: nothing about the link changes then. */
  disabled: boolean; busy: string | null; act: Act; onChanged: () => Promise<unknown>;
}) {
  const link = view.link;
  const tz = view.nightTimeZone;
  const [removing, setRemoving] = useState(false);
  if (!owner) {
    return (
      <Stack gap={6}>
        <Text fw={600} fz="sm">Live link</Text>
        <Text fz="sm">{link?.saved ? `A live link is saved (${dateOf(link.savedAt, tz)}). Last used: ${link.lastUsedAt ? dateOf(link.lastUsedAt, tz) : 'never'}.` : 'No live link.'}</Text>
      </Stack>
    );
  }
  const saved = !!link?.saved;
  const shared = link?.sharedFrom ?? null;
  return (
    <Stack gap={6}>
      <Text fw={600} fz="sm">Live link</Text>
      {practice
        ? <UseLinkOf clientId={clientId} clientName={clientName} hasOwn={saved && !shared} disabled={disabled} onChanged={onChanged} />
        : <LinkFormCard clientId={clientId} saved={saved} shadow={!!view.shadow} disabled={disabled} act={act} />}
      {saved && link && (
        <>
          <Text fz="sm">
            {shared ? `Using the link of ${shared.name} since ${atOf(link.savedAt, tz)} (set by ${link.savedBy})` : `Saved ${atOf(link.savedAt, tz)} by ${link.savedBy}`}. Last used: {link.lastUsedAt ? atOf(link.lastUsedAt, tz) : 'never'}.
          </Text>
          <LastTest link={link} tz={tz} />
          <Group gap="xs" align="center">
            <Button size="compact-sm" variant="default" loading={busy === 'link-test'} disabled={disabled} onClick={() => void act('link-test', () => operatorApi(dataImportPath(clientId, '/link/test'), { method: 'POST', json: {} }), 'The test is queued.')}>Test link</Button>
            <Button size="compact-sm" variant="default" color="red" disabled={disabled || !!view.shadow} onClick={() => setRemoving(true)}>Remove</Button>
            {view.shadow && <Text fz="sm" c="dimmed" role="status">{StopShadowFirst}</Text>}
          </Group>
          <ConfirmModal opened={removing} onClose={() => setRemoving(false)} title="Remove the live link" confirmLabel="Remove"
            onConfirm={async () => { await operatorApi(dataImportPath(clientId, '/link'), { method: 'DELETE' }); await onChanged(); done('The live link was removed.'); }}>
            {shared
              ? `${clientName} stops using the link of ${shared.name}. That client's link stays.`
              : 'The saved server, login and password are deleted, and so is the link of every practice copy that uses this one. You would need to enter them again.'}
          </ConfirmModal>
        </>
      )}
    </Stack>
  );
}
