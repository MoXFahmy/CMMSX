import { Alert, Badge, Button, Card, Checkbox, Group, Loader, Modal, SimpleGrid, Stack, Switch, Table, Text, Textarea, TextInput } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useParams } from 'react-router';
import { PageHeader } from '@/components/PageHeader';
import { StatusChip } from '@/components/StatusChip';
import { OperatorApiError, errorText, operatorApi } from './api';
import {
  CLIENTS_KEY, clientKey, endsOnWarning, fmtDate, fmtDateTime, formatBytes, logKey, needsNewEnd, planBody, planFrom, planProblem, seatCell, stateChip, todayText, tomorrowText,
  type ClientAdmin, type ClientDetail, type ClientExport, type ClientVisit, type PlanValues,
} from './clients';
import { DataImport } from './DataImportSection';
import { DeleteClientModal } from './DeleteClientModal';
import { History } from './History';
import { LogTable } from './LogTable';
import { PlanForm } from './PlanForm';
import { ConfirmModal, done, failed, REASON_MAX, useOperator } from './ui';

const money = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });

const Fact = ({ label, children }: { label: string; children: React.ReactNode }) => (
  <div><Text c="dimmed" fz="xs" className="cmx-label">{label}</Text><Text fz="sm" component="div">{children}</Text></div>
);

/** Whether an export is still being built (the page keeps asking while one is). */
export const exportBusy = (e: ClientExport) => e.status === 'Queued' || e.status === 'Running';

/** Bring a suspended or read-only client back: a reason, and a new end date or "No end" (required once Ends on has passed). */
function ReactivateModal({ client, opened, onClose, onDone }: { client: ClientDetail; opened: boolean; onClose: () => void; onDone: () => Promise<unknown> }) {
  const [reason, setReason] = useState(''); const [endsOn, setEndsOn] = useState(''); const [noEnd, setNoEnd] = useState(false);
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null);
  const passed = needsNewEnd(client.endsOn, todayText());
  useEffect(() => { if (opened) { setReason(''); setEndsOn(''); setNoEnd(false); setError(null); } }, [opened]);
  const ready = reason.trim().length > 0 && (!passed || noEnd || endsOn !== '');
  const submit = async () => {
    setBusy(true); setError(null);
    try {
      await operatorApi(`/clients/${client.id}/reactivate`, { method: 'POST', json: { reason: reason.trim(), endsOn: noEnd ? null : endsOn || null, noEnd } });
      await onDone(); done(`${client.name} is back.`); onClose();
    } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  };
  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title={`Reactivate ${client.name}`}>
      <Stack>
        <Text size="sm">{passed ? `Ends on (${fmtDate(client.endsOn)}) has passed, so choose a new end date, or No end.` : 'The client comes back as soon as you confirm. You can also set a new end date.'}</Text>
        <TextInput type="date" label="New end date" required={passed} disabled={noEnd} value={endsOn} onChange={(e) => setEndsOn(e.currentTarget.value)} min={tomorrowText()} />
        <Checkbox label="No end" checked={noEnd} onChange={(e) => setNoEnd(e.currentTarget.checked)} />
        <TextInput label="Reason" required maxLength={REASON_MAX} value={reason} onChange={(e) => setReason(e.currentTarget.value)} />
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end"><Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button><Button loading={busy} disabled={!ready} onClick={submit}>Reactivate</Button></Group>
      </Stack>
    </Modal>
  );
}

function PlanCard({ client, owner, onSaved }: { client: ClientDetail; owner: boolean; onSaved: () => Promise<unknown> }) {
  const [editing, setEditing] = useState(false);
  const [plan, setPlan] = useState<PlanValues>(planFrom(client));
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null);
  const start = () => { setPlan(planFrom(client)); setError(null); setEditing(true); };
  const [warning, setWarning] = useState<string | null>(null);
  const persist = async () => { await operatorApi(`/clients/${client.id}/plan`, { method: 'PUT', json: planBody(plan) }); await onSaved(); done('Plan saved.'); setEditing(false); };
  const save = async () => {
    const problem = planProblem(plan);
    if (problem) { setError(problem); return; }
    setError(null);
    // An Ends on of today or earlier takes effect at once: ask first.
    const ask = endsOnWarning(client, plan, todayText());
    if (ask) { setWarning(ask); return; }
    setBusy(true);
    try { await persist(); }
    catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  };
  return (
    <Card withBorder p="md">
      <Group justify="space-between" mb="sm"><Text fw={600}>Plan</Text>{owner && !editing && <Button size="compact-sm" variant="default" onClick={start}>Edit plan</Button>}</Group>
      {editing ? (
        <Stack>
          <PlanForm value={plan} onChange={setPlan} />
          {error && <Alert color="red" role="alert">{error}</Alert>}
          <Group justify="flex-end"><Button variant="default" onClick={() => setEditing(false)} disabled={busy}>Cancel</Button><Button loading={busy} onClick={save}>Save plan</Button></Group>
          <ConfirmModal opened={warning != null} onClose={() => setWarning(null)} title="Save this plan?" confirmLabel="Save anyway" color="orange" onConfirm={persist}>{warning}</ConfirmModal>
        </Stack>
      ) : (
        <SimpleGrid cols={{ base: 2, sm: 3 }}>
          <Fact label="Kind">{client.kind}</Fact>
          <Fact label="Office users limit">{client.officeLimit ?? 'No limit'}</Fact>
          <Fact label="Technicians limit">{client.technicianLimit ?? 'No limit'}</Fact>
          <Fact label="Starts on">{fmtDate(client.startsOn)}</Fact>
          <Fact label="Ends on">{client.endsOn ? fmtDate(client.endsOn) : 'No end'}</Fact>
          <Fact label="Language">{client.defaultLanguage === 'ar' ? 'Arabic' : 'English'}</Fact>
          {client.notes && <div style={{ gridColumn: '1 / -1' }}><Fact label="Notes">{client.notes}</Fact></div>}
        </SimpleGrid>
      )}
    </Card>
  );
}

/** What the two recovery actions tell the Owner before they run (0.30.0). */
export const RESET_TWO_STEP_NOTE = 'Their authenticator app, recovery codes and passkeys are removed and they are signed out on every device. Their password stays. At their next sign-in they set up two-step again if the organization requires it, otherwise they go straight in. They are e-mailed that CWorks support did this.';
export const CLEAR_NETWORKS_NOTE = 'The organization\'s allowed networks list is emptied, so office users can sign in from anywhere again at once. Their administrator can set a new list from Settings.';

export function Admins({ client, owner = false, onChanged }: { client: ClientDetail; owner?: boolean; onChanged: () => Promise<unknown> }) {
  const [signingOut, setSigningOut] = useState<ClientAdmin | null>(null);
  const [resetting, setResetting] = useState<ClientAdmin | null>(null);
  const resend = async (a: ClientAdmin) => {
    try { const r = await operatorApi<{ purpose: string }>(`/clients/${client.id}/admins/${a.id}/resend-invite`, { method: 'POST', json: {} }); await onChanged(); done(r.purpose === 'Invite' ? `A new invitation was e-mailed to ${a.fullName}.` : `A password reset link was e-mailed to ${a.fullName}.`); }
    catch (e) { failed(e); }
  };
  return (
    <Card withBorder p="md">
      <Text fw={600} mb="sm">Administrators</Text>
      {client.admins.length === 0 ? <Text c="dimmed" fz="sm">No active administrator.</Text> : (
        <Table.ScrollContainer minWidth={520}>
          <Table verticalSpacing="xs">
            <Table.Tbody>
              {client.admins.map((a) => (
                <Table.Tr key={a.id}>
                  <Table.Td><Text fw={500}>{a.fullName}</Text><Text c="dimmed" fz="xs">{a.email}</Text></Table.Td>
                  <Table.Td><Text fz="sm">{a.invited ? 'Invited, no password yet' : a.lastSignInAt ? `Last signed in ${fmtDateTime(a.lastSignInAt)}` : 'Never signed in'}</Text></Table.Td>
                  <Table.Td><Group gap="xs" justify="flex-end" wrap="nowrap">
                    <Button size="compact-sm" variant="default" onClick={() => void resend(a)}>Resend link</Button>
                    <Button size="compact-sm" variant="default" onClick={() => setSigningOut(a)}>Sign out everywhere</Button>
                    {owner && <Button size="compact-sm" variant="default" onClick={() => setResetting(a)}>Reset two-step</Button>}
                  </Group></Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
      <ConfirmModal opened={signingOut != null} onClose={() => setSigningOut(null)} title={`Sign ${signingOut?.fullName ?? ''} out everywhere`} confirmLabel="Sign out everywhere"
        onConfirm={async () => { await operatorApi(`/clients/${client.id}/admins/${signingOut!.id}/sign-out`, { method: 'POST', json: {} }); await onChanged(); done(`${signingOut!.fullName} was signed out on every device.`); }}>
        Every device {signingOut?.fullName} is signed in on is signed out now, and any password link already e-mailed to them stops working.
      </ConfirmModal>
      <ConfirmModal opened={resetting != null} onClose={() => setResetting(null)} title={`Reset two-step for ${resetting?.fullName ?? ''}`} confirmLabel="Reset two-step"
        onConfirm={async () => { await operatorApi(`/clients/${client.id}/admins/${resetting!.id}/reset-two-step`, { method: 'POST', json: {} }); await onChanged(); done(`Two-step was reset for ${resetting!.fullName}.`); }}>
        {RESET_TWO_STEP_NOTE}
      </ConfirmModal>
    </Card>
  );
}

/** The path of a ready export's download. A same-origin link: the browser streams the file to disk and sends the console's cookie, so a large export never goes through the page's memory. */
export const downloadPath = (clientId: string, exportId: string) => `/api/operator/clients/${clientId}/exports/${exportId}/download`;

function Exports({ client, owner, onChanged }: { client: ClientDetail; owner: boolean; onChanged: () => Promise<unknown> }) {
  const [busy, setBusy] = useState(false);
  const start = async () => {
    setBusy(true);
    try { await operatorApi(`/clients/${client.id}/exports`, { method: 'POST', json: {} }); await onChanged(); done('The export has started. It is ready in a few minutes.'); }
    catch (e) { failed(e); } finally { setBusy(false); }
  };
  return (
    <Card withBorder p="md">
      <Group justify="space-between" mb="sm"><Text fw={600}>Exports</Text>{owner && <Button size="compact-sm" loading={busy} onClick={start}>Start an export</Button>}</Group>
      <Text c="dimmed" fz="xs" mb="xs">A full copy of the client's data, ready to download for 7 days. Download it before deleting the client: the export is deleted with it.</Text>
      {client.exports.length === 0 ? <Text c="dimmed" fz="sm">No exports yet.</Text> : (
        <Table.ScrollContainer minWidth={560}>
          <Table verticalSpacing="xs">
            <Table.Thead><Table.Tr><Table.Th>Asked</Table.Th><Table.Th>By</Table.Th><Table.Th>Status</Table.Th><Table.Th>Size</Table.Th><Table.Th>Download until</Table.Th><Table.Th w={1} /></Table.Tr></Table.Thead>
            <Table.Tbody>
              {client.exports.map((e) => (
                <Table.Tr key={e.id}>
                  <Table.Td>{fmtDateTime(e.requestedAt)}</Table.Td><Table.Td>{e.requestedBy}</Table.Td>
                  <Table.Td>{exportBusy(e) ? <Group gap={6}><Loader size={12} />{e.status}</Group> : e.status}{e.downloadedAt && <Text span c="dimmed" fz="xs"> · downloaded {fmtDate(e.downloadedAt)}</Text>}</Table.Td>
                  <Table.Td>{formatBytes(e.size)}</Table.Td><Table.Td>{fmtDate(e.expiresAt)}</Table.Td>
                  <Table.Td>{owner && e.status === 'Ready' && <Button component="a" href={downloadPath(client.id, e.id)} download size="compact-sm" variant="default" onClick={() => setTimeout(() => void onChanged(), 4000)}>Download</Button>}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
    </Card>
  );
}

/** Whether CWorks support can go into a client: not while it is suspended or waiting to be deleted (the server refuses too). */
export const canOpen = (state: string) => state !== 'Suspended' && state !== 'DueForDeletion';
const VISIT_REASON_MAX = 200;

/** The dialog's text (spec 6.2) with the client's and the operator's names filled in; also what the tests read. */
export function OpenClientBody({ clientName, operatorName, reason, onReason }: { clientName: string; operatorName: string; reason: string; onReason: (v: string) => void }) {
  return (
    <Stack>
      <Text fw={600}>{`Open ${clientName} as CWorks support`}</Text>
      <Text size="sm">{`You'll have full administrator access. Every change shows in their history as "CWorks (${operatorName})".`}</Text>
      <Text size="sm">Their administrators are told by e-mail (once a day) and their people see a banner while you're inside.</Text>
      <Text size="sm">This browser is signed out of any CMX organization it's signed in to.</Text>
      <Textarea label="Reason (optional, shown to the client)" autosize minRows={2} maxLength={VISIT_REASON_MAX} value={reason} onChange={(e) => onReason(e.currentTarget.value)} data-autofocus />
    </Stack>
  );
}

function OpenClientModal({ client, operatorName, opened, onClose }: { client: ClientDetail; operatorName: string; opened: boolean; onClose: () => void }) {
  const [reason, setReason] = useState(''); const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (opened) { setReason(''); setError(null); } }, [opened]);
  const submit = async () => {
    setBusy(true); setError(null);
    try {
      await operatorApi(`/clients/${client.id}/open`, { method: 'POST', json: { reason: reason.trim() || null } });
      window.location.assign('/'); // a full load, so the client app starts fresh with the new cookie
    } catch (e) { setError(errorText(e)); setBusy(false); }
  };
  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title="Open client" centered>
      <Stack>
        <OpenClientBody clientName={client.name} operatorName={operatorName} reason={reason} onReason={setReason} />
        {error && <Alert color="red" role="alert">{error}</Alert>}
        <Group justify="flex-end"><Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button><Button loading={busy} onClick={submit}>Open client</Button></Group>
      </Stack>
    </Modal>
  );
}

const VISIT_ENDS: Record<string, string> = {
  Left: 'Left', ConsoleSignedOut: 'Signed out of the console', ConsoleSessionEnded: 'Console session ended', OperatorChanged: 'Operator reset or deactivated',
  OpenedAnother: 'Opened another client', Network: "Outside CWorks' networks", ClientUnavailable: 'Client suspended or deleted', OpenFailed: "Open didn't finish",
};
/** How a visit ended, in words; no end means the operator is still inside. */
export const visitEnd = (how: string | null | undefined) => (how ? (VISIT_ENDS[how] ?? how) : 'Still inside');

const VISITS_SHOWN = 20;
/** CWorks support visits to this client, newest first (the last 20). */
export function Visits({ visits }: { visits: ClientVisit[] }) {
  const rows = [...visits].sort((a, b) => b.startedAt.localeCompare(a.startedAt)).slice(0, VISITS_SHOWN);
  return (
    <Card withBorder p="md">
      <Text fw={600} mb="sm">Visits</Text>
      {rows.length === 0 ? <Text c="dimmed" fz="sm">No visits yet.</Text> : (
        <Table.ScrollContainer minWidth={520}>
          <Table verticalSpacing="xs">
            <Table.Thead><Table.Tr><Table.Th>Operator</Table.Th><Table.Th>Started</Table.Th><Table.Th>Ended</Table.Th><Table.Th>How it ended</Table.Th><Table.Th>Reason</Table.Th></Table.Tr></Table.Thead>
            <Table.Tbody>
              {rows.map((v, i) => (
                <Table.Tr key={`${v.startedAt}-${i}`}>
                  <Table.Td>{v.operatorName}</Table.Td><Table.Td>{fmtDateTime(v.startedAt)}</Table.Td><Table.Td>{v.endedAt ? fmtDateTime(v.endedAt) : ''}</Table.Td>
                  <Table.Td>{visitEnd(v.endedHow)}</Table.Td><Table.Td>{v.reason ?? ''}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
    </Card>
  );
}

/** The buttons in the client page's header: Open client for every operator (unless the client is suspended or due for deletion), the rest for Owners. */
export function HeaderActions({ client: c, signedIn, owner, onOpen, onClear, onSuspend, onReactivate, onDelete }: {
  client: Pick<ClientDetail, 'state' | 'suspendedManually'>; signedIn: boolean; owner: boolean;
  onOpen: () => void; onClear: () => void; onSuspend: () => void; onReactivate: () => void; onDelete: () => void;
}) {
  const stopped = c.state === 'Suspended' || c.state === 'DueForDeletion';
  return (
    <>
      {canOpen(c.state) && signedIn && <Button onClick={onOpen}>Open client</Button>}
      {owner && (
        <>
          <Button variant="default" onClick={onClear}>Clear allowed networks</Button>
          {!stopped && !c.suspendedManually && <Button color="red" variant="light" onClick={onSuspend}>Suspend</Button>}
          {(c.suspendedManually || c.state === 'ReadOnly' || stopped) && <Button onClick={onReactivate}>Reactivate</Button>}
          {stopped && <Button color="red" onClick={onDelete}>Delete…</Button>}
        </>
      )}
    </>
  );
}

/**
 * The Practice switch (0.45.0, Owner only): a practice copy sends no e-mail, no push and nothing to a supplier, and may use another client's live
 * link. The server refuses it for a client in shadow sync, and says so. Support sees whether the client is one.
 */
export function PracticeSwitch({ clientId, practice, owner, onChanged }: { clientId: string; practice: boolean; owner: boolean; onChanged: () => Promise<unknown> }) {
  const [busy, setBusy] = useState(false);
  const change = async (next: boolean) => {
    setBusy(true);
    try { await operatorApi(`/clients/${clientId}/practice`, { method: 'PUT', json: { practice: next } }); await onChanged(); done(next ? 'Marked as a practice copy.' : 'No longer a practice copy.'); }
    catch (e) { failed(e); }
    finally { setBusy(false); }
  };
  return (
    <Card withBorder p="md">
      <Group justify="space-between" align="flex-start" wrap="wrap">
        <div>
          <Text fw={600}>Practice copy</Text>
          <Text c="dimmed" fz="sm">A practice copy sends no e-mail, no push and nothing to suppliers. It may use another client's live link.</Text>
        </div>
        {owner ? <Switch aria-label="Practice copy" checked={practice} disabled={busy} onChange={(e) => void change(e.currentTarget.checked)} /> : <Text fz="sm">{practice ? 'Yes' : 'No'}</Text>}
      </Group>
    </Card>
  );
}

/** One client: state and dates, plan, usage, twelve months of history, administrators, exports, the client's log, and the owner's actions (suspend, reactivate, delete). */
export function ClientPage() {
  const { id = '' } = useParams();
  const me = useOperator();
  const owner = me?.role === 'Owner';
  const qc = useQueryClient();
  // Once the client is deleted the page stops asking for it (it would answer 404), so the deletion record stays on screen until "Done".
  const [deleted, setDeleted] = useState(false);
  const q = useQuery({
    enabled: !deleted,
    queryKey: clientKey(id), queryFn: () => operatorApi<ClientDetail>(`/clients/${id}`), retry: (n, e) => !(e instanceof OperatorApiError && e.status === 404) && n < 2,
    refetchInterval: (query) => (!deleted && query.state.data?.exports.some(exportBusy) ? 5000 : false),
  });
  const [opening, open] = useDisclosure(); const [suspending, suspend] = useDisclosure(); const [reactivating, reactivate] = useDisclosure(); const [deleting, del] = useDisclosure(); const [clearing, clear] = useDisclosure();
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: clientKey(id) }), qc.invalidateQueries({ queryKey: CLIENTS_KEY }), qc.invalidateQueries({ queryKey: logKey() })]);

  if (q.isLoading) return <Loader size="sm" />;
  if (!q.data || (q.isError && !deleted)) return <Alert color="red">{errorText(q.error)}</Alert>;
  const c = q.data;
  const chip = stateChip(c.state);
  const stopped = c.state === 'Suspended' || c.state === 'DueForDeletion';
  const u = c.usage;
  return (
    <>
      <PageHeader title={c.name} subtitle={`${c.slug} · ${c.kind}`} crumbs={[{ label: 'Clients', to: '/operator' }, { label: c.name }]} badge={<Group gap="xs"><StatusChip tone={chip.tone} label={chip.label} size="md" />{c.setupSince && <StatusChip tone="waiting" label="Being set up" size="md" />}{c.practice && <StatusChip tone="waiting" label="Practice copy" size="md" />}</Group>}
        actions={<HeaderActions client={c} signedIn={me != null} owner={owner} onOpen={open.open} onClear={clear.open} onSuspend={suspend.open} onReactivate={reactivate.open} onDelete={del.open} />}/>
      <Stack>
        {c.state !== 'Active' && (
          <Alert color={c.state === 'EndingSoon' ? 'yellow' : c.state === 'ReadOnly' ? 'orange' : 'red'} title={chip.label}>
            {c.suspendedManually && <div>Suspended by hand: new dates won't lift it. Press Reactivate to bring it back.</div>}
            {c.state === 'EndingSoon' && <div>Ends on {fmtDate(c.endsOn)}.</div>}
            {c.state === 'ReadOnly' && <div>Read-only since {fmtDate(c.endsOn)}; it is suspended on {fmtDate(c.readOnlyUntil)}.</div>}
            {stopped && <div>Nobody can sign in. {c.deletionDueOn ? `Due for deletion on ${fmtDate(c.deletionDueOn)}.` : ''}</div>}
            {c.stateChangedAt && <div>State changed {fmtDateTime(c.stateChangedAt)}.</div>}
          </Alert>
        )}
        <SimpleGrid cols={{ base: 1, lg: 2 }} spacing="md">
          <PlanCard client={c} owner={owner} onSaved={refresh} />
          <Card withBorder p="md">
            <Text fw={600} mb="sm">Usage</Text>
            <SimpleGrid cols={{ base: 2, sm: 3 }}>
              <Fact label="Office users">{seatCell(u.office, c.officeLimit)}</Fact>
              <Fact label="Technicians">{seatCell(u.technicians, c.technicianLimit)}</Fact>
              <Fact label="Requesters">{u.requesters}</Fact>
              <Fact label="Active (30 days)">{u.activePeople30}</Fact>
              <Fact label="Devices signed in">{u.devices}</Fact>
              <Fact label="Last sign-in">{fmtDateTime(u.lastSignInAt)}</Fact>
              <Fact label="Storage">{formatBytes(u.storageBytes)}</Fact>
              <Fact label="Work orders (30 days)">{u.workOrders30}</Fact>
              <Fact label="AI this month">{u.aiActionsMonth} · {money.format(u.aiCostMonth)}</Fact>
            </SimpleGrid>
            {((c.officeLimit != null && u.office > c.officeLimit) || (c.technicianLimit != null && u.technicians > c.technicianLimit)) && <Badge color="red" variant="light" mt="sm">Over a limit</Badge>}
          </Card>
        </SimpleGrid>
        <PracticeSwitch clientId={c.id} practice={!!c.practice} owner={owner} onChanged={refresh} />
        <Card withBorder p="md"><Text fw={600} mb="sm">Last 12 months</Text><History months={c.history} /></Card>
        <Admins client={c} owner={owner} onChanged={refresh} />
        <DataImport clientId={c.id} clientName={c.name} owner={owner} practice={!!c.practice} onChanged={refresh} />
        <Exports client={c} owner={owner} onChanged={refresh} />
        <Card withBorder p="md"><Text fw={600} mb="sm">Operator log for this client</Text><LogTable entries={c.log} showClient={false} /></Card>
        <Visits visits={c.visits ?? []} />
      </Stack>
      {me && canOpen(c.state) && <OpenClientModal client={c} operatorName={me.fullName} opened={opening} onClose={open.close} />}
      {owner && (
        <>
          <ConfirmModal opened={suspending} onClose={suspend.close} title={`Suspend ${c.name}`} confirmLabel="Suspend" reasonLabel="Reason"
            onConfirm={async (reason) => { await operatorApi(`/clients/${id}/suspend`, { method: 'POST', json: { reason } }); await refresh(); done(`${c.name} is suspended.`); }}>
            Everyone at {c.name} is signed out at once and can't sign in until you reactivate it. Its data is kept; deletion falls due 90 days from today.
          </ConfirmModal>
          <ConfirmModal opened={clearing} onClose={clear.close} title={`Clear allowed networks for ${c.name}`} confirmLabel="Clear allowed networks"
            onConfirm={async () => { await operatorApi(`/clients/${id}/clear-networks`, { method: 'POST', json: {} }); await refresh(); done(`${c.name}'s allowed networks were cleared.`); }}>
            {CLEAR_NETWORKS_NOTE}
          </ConfirmModal>
          <ReactivateModal client={c} opened={reactivating} onClose={reactivate.close} onDone={refresh} />
          {stopped && <DeleteClientModal client={c} opened={deleting} onClose={del.close} onDeleted={() => { setDeleted(true); void qc.cancelQueries({ queryKey: clientKey(id) }); }} />}
        </>
      )}
    </>
  );
}
