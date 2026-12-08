import { Button, Group, Stack, Table, Text } from '@mantine/core';
import { useState } from 'react';
import { operatorApi } from './api';
import {
  FINAL_SYNC_ASK, REMOVALS_ASK, atOf, canStartShadow, dataImportPath, isOpen, jobLine, shortAt, startShadowBlocker, syncJobs,
  type DataImportView, type LegacyJob,
} from './dataImport';
import { ConfirmModal, done } from './ui';
import { SyncReport } from './SyncReport';

type Act = (name: string, run: () => Promise<unknown>, ok?: string) => Promise<boolean>;
const ended = (j: Pick<LegacyJob, 'status'>) => j.status === 'Done' || j.status === 'Failed' || j.status === 'Stopped';

/** The last 30 syncs (when, what started it, how it went), the newest first; picking one shows its report below. */
function SyncList({ clientId, view, selected, onSelect }: { clientId: string; view: DataImportView; selected: string | null; onSelect: (id: string) => void }) {
  const syncs = syncJobs(view);
  const tz = view.nightTimeZone;
  const shown = selected ?? syncs.find(ended)?.id ?? null;
  if (syncs.length === 0) return <Text c="dimmed" fz="sm">No sync yet.</Text>;
  return (
    <Stack gap="xs">
      <Table.ScrollContainer minWidth={520}>
        <Table verticalSpacing="xs" fz="sm">
          <Table.Thead><Table.Tr><Table.Th>When</Table.Th><Table.Th>Started by</Table.Th><Table.Th>Result</Table.Th><Table.Th /></Table.Tr></Table.Thead>
          <Table.Tbody>
            {syncs.map((j) => (
              <Table.Tr key={j.id} bg={j.id === shown ? 'var(--mantine-color-gray-light)' : undefined}>
                <Table.Td style={{ whiteSpace: 'nowrap' }}>{shortAt(j.startedAt ?? j.createdAt, tz)}</Table.Td>
                <Table.Td>{j.startedBy}</Table.Td>
                <Table.Td>{isOpen(j) ? `${j.status} · ${jobLine(j, new Date(), tz)}` : jobLine(j, new Date(), tz)}</Table.Td>
                <Table.Td w={1}>{ended(j) && <Button size="compact-xs" variant={j.id === shown ? 'light' : 'default'} onClick={() => onSelect(j.id)}>Report</Button>}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {shown && <SyncReport clientId={clientId} jobId={shown} tz={tz} />}
    </Stack>
  );
}

/**
 * The Shadow sync part (0.45.0): whether CMX copies the client's live 4CSQL database every night and since when, the buttons that start, run and
 * stop it (Owner only), and the last 30 syncs with the selected one's report. Support sees the state and the syncs, and has no buttons.
 */
export function ShadowPart({ clientId, view, owner, practice, open, busy, act, onChanged }: {
  clientId: string; view: DataImportView; owner: boolean; practice: boolean; open: LegacyJob | undefined; busy: string | null; act: Act; onChanged: () => Promise<unknown>;
}) {
  const tz = view.nightTimeZone;
  const [selected, setSelected] = useState<string | null>(null);
  const [applying, setApplying] = useState(false);
  const [finalising, setFinalising] = useState(false);
  const shadow = view.shadow ?? null;
  const hasSyncs = syncJobs(view).length > 0;
  const ownLink = !!view.link?.saved && !view.link.sharedFrom;
  // A practice copy runs none, and a client with no link of its own and no sync has nothing to show.
  if (practice && !shadow && !hasSyncs) return null;
  if (!shadow && !hasSyncs && !(owner && ownLink)) return null;
  const post = (path: string, json: unknown) => () => operatorApi(dataImportPath(clientId, path), { method: 'POST', json });
  const sync = (applyRemovals: boolean, final: boolean) => post('/shadow/sync', { applyRemovals, final })();
  const startBlocker = startShadowBlocker(view);
  const large = (view.linkCheck?.measuredMb ?? 0) > view.largeMb;
  const hold = !!open || busy != null;
  return (
    <Stack gap={6}>
      <Text fw={600} fz="sm">Shadow sync</Text>
      <Text fz="sm" role="status">{shadow ? `Shadow since ${atOf(shadow.since, tz)}, started by ${shadow.startedBy ?? 'unknown'}` : 'Shadow sync is off.'}</Text>
      {owner && !practice && (
        <>
          <Group gap="xs" wrap="wrap" align="center">
            {!shadow ? (
              <>
                <Button size="compact-sm" loading={busy === 'shadow-start'} disabled={!canStartShadow(view) || busy != null} onClick={() => void act('shadow-start', post('/shadow/start', {}), 'Shadow sync is starting: the first copy is queued.')}>Start shadow sync</Button>
                {startBlocker && <Text fz="sm" c="dimmed" role="status">{startBlocker}</Text>}
              </>
            ) : (
              <>
                <Button size="compact-sm" loading={busy === 'sync'} disabled={hold} onClick={() => void act('sync', () => sync(false, false), 'The sync is queued.')}>Sync now</Button>
                <Button size="compact-sm" variant="default" disabled={hold} onClick={() => setApplying(true)}>Sync now and apply removals</Button>
                <Button size="compact-sm" variant="default" disabled={hold} onClick={() => setFinalising(true)}>Final sync</Button>
                <Button size="compact-sm" variant="default" color="red" loading={busy === 'shadow-stop'} disabled={busy != null} onClick={() => void act('shadow-stop', post('/shadow/stop', {}), 'Shadow sync is off.')}>Stop shadow sync</Button>
              </>
            )}
          </Group>
          {shadow && large && <Text fz="sm" c="dimmed">This link is large, so a sync waits for the night window, {view.nightStart}–{view.nightEnd} ({tz.replace('_', ' ')}). A final sync runs now.</Text>}
        </>
      )}
      <SyncList clientId={clientId} view={view} selected={selected} onSelect={setSelected} />
      {owner && (
        <>
          <ConfirmModal opened={applying} onClose={() => setApplying(false)} title="Sync now and apply removals" confirmLabel="Sync and remove"
            onConfirm={async () => { await sync(true, false); await onChanged(); done('The sync is queued; removals are let through this time.'); }}>
            {REMOVALS_ASK}
          </ConfirmModal>
          <ConfirmModal opened={finalising} onClose={() => setFinalising(false)} title="Final sync" confirmLabel="Run the final sync" color="blue"
            onConfirm={async () => { await sync(false, true); await onChanged(); done('The final sync is queued.'); }}>
            {FINAL_SYNC_ASK}
          </ConfirmModal>
        </>
      )}
    </Stack>
  );
}
