import { Alert, Badge, Button, Card, Group, Loader, Menu, Modal, Select, Stack, Switch, Table, Text, TextInput, ActionIcon } from '@mantine/core';
import { IconDots, IconPlus } from '@tabler/icons-react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type FormEvent } from 'react';
import { PageHeader } from '@/components/PageHeader';
import { operatorApi, errorText, type OperatorRole } from './api';
import { OPERATORS_KEY, fmtDate, fmtDateTime, logKey } from './clients';
import { ConfirmModal, done, failed, useOperator } from './ui';

export type OperatorRow = {
  id: string; email: string; fullName: string; role: OperatorRole; isActive: boolean; setUp: boolean; setupLinkExpires: string | null;
  locked: boolean; lastSignInAt: string | null; createdAt: string;
};

const ROLES = [{ value: 'Owner', label: 'Owner' }, { value: 'Support', label: 'Support' }];

/** The words under an operator's name: not set up yet (and when the link runs out), locked, inactive, or when they last signed in. */
export function operatorStatus(o: Pick<OperatorRow, 'isActive' | 'setUp' | 'setupLinkExpires' | 'locked' | 'lastSignInAt'>): string {
  if (!o.isActive) return 'Inactive';
  if (!o.setUp) return o.setupLinkExpires ? `Setup link sent, runs out ${fmtDateTime(o.setupLinkExpires)}` : 'Setup link not sent';
  if (o.locked) return 'Locked after failed sign-ins';
  return o.lastSignInAt ? `Last signed in ${fmtDateTime(o.lastSignInAt)}` : 'Never signed in';
}

export const RESET_WARNING = "This clears their password and authenticator app, ends every session they have, and e-mails them a new setup link (valid for 24 hours). They can't sign in until they finish setting up again.";

function AddOperatorModal({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  const qc = useQueryClient();
  const [email, setEmail] = useState(''); const [fullName, setFullName] = useState(''); const [role, setRole] = useState<string>('Support');
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (opened) { setEmail(''); setFullName(''); setRole('Support'); setError(null); } }, [opened]);
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null);
    try {
      await operatorApi('/operators', { method: 'POST', json: { email: email.trim(), fullName: fullName.trim(), role } });
      await Promise.all([qc.invalidateQueries({ queryKey: OPERATORS_KEY }), qc.invalidateQueries({ queryKey: logKey() })]);
      done(`${fullName.trim()} has been e-mailed a setup link (valid for 24 hours).`); onClose();
    } catch (x) { setError(errorText(x)); } finally { setBusy(false); }
  };
  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title="Add operator">
      <form onSubmit={submit}><Stack>
        <TextInput label="Full name" required maxLength={200} value={fullName} onChange={(e) => setFullName(e.currentTarget.value)} data-autofocus />
        <TextInput label="E-mail" type="email" required value={email} onChange={(e) => setEmail(e.currentTarget.value)} />
        <Select label="Role" description="Owners change things; Support reads, resends administrators' links and signs them out." data={ROLES} value={role} onChange={(v) => v && setRole(v)} allowDeselect={false} />
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end"><Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button><Button type="submit" loading={busy}>Add and e-mail setup link</Button></Group>
      </Stack></form>
    </Modal>
  );
}

function ChangeModal({ op, onClose }: { op: OperatorRow | null; onClose: () => void }) {
  const qc = useQueryClient();
  const [role, setRole] = useState<string>('Support'); const [active, setActive] = useState(true);
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (op) { setRole(op.role); setActive(op.isActive); setConfirming(false); setError(null); } }, [op]);
  if (!op) return null;
  const deactivating = op.isActive && !active;
  const save = async () => {
    setBusy(true); setError(null);
    try {
      await operatorApi(`/operators/${op.id}`, { method: 'PUT', json: { role, isActive: active } });
      await Promise.all([qc.invalidateQueries({ queryKey: OPERATORS_KEY }), qc.invalidateQueries({ queryKey: logKey() })]);
      done('Saved.'); onClose();
    } catch (x) { setError(errorText(x)); setConfirming(false); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={busy ? () => {} : onClose} title={`Change ${op.fullName}`}>
      <Stack>
        {confirming ? (
          <Text size="sm">Deactivate {op.fullName}? Their sessions end at once and they can't sign in until an Owner turns them on again.</Text>
        ) : (
          <>
            <Select label="Role" data={ROLES} value={role} onChange={(v) => v && setRole(v)} allowDeselect={false} />
            <Switch label="Active" checked={active} onChange={(e) => setActive(e.currentTarget.checked)} />
          </>
        )}
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={confirming ? () => setConfirming(false) : onClose} disabled={busy}>{confirming ? 'Back' : 'Cancel'}</Button>
          {confirming
            ? <Button color="red" loading={busy} onClick={save}>Deactivate</Button>
            : <Button loading={busy} onClick={deactivating ? () => setConfirming(true) : save}>{deactivating ? 'Continue' : 'Save'}</Button>}
        </Group>
      </Stack>
    </Modal>
  );
}

/** The console's operators (Owners only): add one, change a role or switch someone off, resend a setup link, start a lost sign-in over. */
export function OperatorsPage() {
  const me = useOperator();
  const qc = useQueryClient();
  const q = useQuery({ queryKey: OPERATORS_KEY, queryFn: () => operatorApi<OperatorRow[]>('/operators') });
  const [adding, setAdding] = useState(false);
  const [changing, setChanging] = useState<OperatorRow | null>(null);
  const [resetting, setResetting] = useState<OperatorRow | null>(null);
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: OPERATORS_KEY }), qc.invalidateQueries({ queryKey: logKey() })]);
  const resend = async (o: OperatorRow) => {
    try { await operatorApi(`/operators/${o.id}/resend-setup`, { method: 'POST', json: {} }); await refresh(); done(`A new setup link was e-mailed to ${o.fullName}.`); }
    catch (e) { failed(e); }
  };
  return (
    <>
      <PageHeader title="Operators" subtitle="Who can sign in to this console." actions={<Button leftSection={<IconPlus size={16} />} onClick={() => setAdding(true)}>Add operator</Button>} />
      <Card withBorder p="md">
        {q.isLoading ? <Loader size="sm" /> : q.isError ? <Alert color="red">{errorText(q.error)}</Alert> : (
          <Table.ScrollContainer minWidth={640}>
            <Table verticalSpacing="xs">
              <Table.Thead><Table.Tr><Table.Th>Name</Table.Th><Table.Th>Role</Table.Th><Table.Th>Status</Table.Th><Table.Th>Added</Table.Th><Table.Th w={1} /></Table.Tr></Table.Thead>
              <Table.Tbody>
                {(q.data ?? []).map((o) => (
                  <Table.Tr key={o.id}>
                    <Table.Td><Text fw={500}>{o.fullName}{o.id === me?.id && <Badge ml={6} size="xs" variant="light">You</Badge>}</Text><Text c="dimmed" fz="xs">{o.email}</Text></Table.Td>
                    <Table.Td>{o.role}</Table.Td>
                    <Table.Td><Text fz="sm" c={o.isActive ? undefined : 'dimmed'}>{operatorStatus(o)}</Text></Table.Td>
                    <Table.Td>{fmtDate(o.createdAt)}</Table.Td>
                    <Table.Td>
                      <Menu position="bottom-end" withinPortal>
                        <Menu.Target><ActionIcon variant="subtle" aria-label={`Actions for ${o.fullName}`}><IconDots size={16} /></ActionIcon></Menu.Target>
                        <Menu.Dropdown>
                          <Menu.Item onClick={() => setChanging(o)}>Change role or active</Menu.Item>
                          {o.isActive && !o.setUp && <Menu.Item onClick={() => void resend(o)}>Resend setup link</Menu.Item>}
                          {o.isActive && o.id !== me?.id && <Menu.Item color="red" onClick={() => setResetting(o)}>Reset sign-in</Menu.Item>}
                        </Menu.Dropdown>
                      </Menu>
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </Card>
      <AddOperatorModal opened={adding} onClose={() => setAdding(false)} />
      <ChangeModal op={changing} onClose={() => setChanging(null)} />
      <ConfirmModal opened={resetting != null} onClose={() => setResetting(null)} title={`Reset sign-in for ${resetting?.fullName ?? ''}`} confirmLabel="Reset sign-in"
        onConfirm={async () => {
          await operatorApi(`/operators/${resetting!.id}/reset-sign-in`, { method: 'POST', json: {} });
          await refresh(); done(`A new setup link was e-mailed to ${resetting!.fullName}.`);
        }}>{RESET_WARNING}</ConfirmModal>
    </>
  );
}
