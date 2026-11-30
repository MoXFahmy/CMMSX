import { Code, Table, Text } from '@mantine/core';
import { actionLabel, fmtDateTime, type LogEntry } from './clients';

/** One changed field in the log: `{ from, to }` as the server records it, or any value. */
const show = (v: unknown): string => (v == null ? 'none' : typeof v === 'object' ? JSON.stringify(v) : String(v));

/** What a log entry changed, in short words: "endsOn: 2026-03-01 → 2026-06-01". Nothing for an entry without changes. */
export function changeLines(changes: unknown): string[] {
  if (changes == null || typeof changes !== 'object') return [];
  return Object.entries(changes as Record<string, unknown>).map(([k, v]) => {
    if (v && typeof v === 'object' && 'from' in v && 'to' in v) return `${k}: ${show((v as { from: unknown }).from)} → ${show((v as { to: unknown }).to)}`;
    return `${k}: ${show(v)}`;
  });
}

/** The operator log: when, who, what, which client, why. */
export function LogTable({ entries, showClient = true }: { entries: LogEntry[]; showClient?: boolean }) {
  if (entries.length === 0) return <Text c="dimmed" fz="sm">Nothing logged yet.</Text>;
  return (
    <Table.ScrollContainer minWidth={640}>
      <Table verticalSpacing="xs" highlightOnHover>
        <Table.Thead><Table.Tr><Table.Th>When</Table.Th><Table.Th>Who</Table.Th><Table.Th>What</Table.Th>{showClient && <Table.Th>Client</Table.Th>}<Table.Th>Details</Table.Th></Table.Tr></Table.Thead>
        <Table.Tbody>
          {entries.map((e) => (
            <Table.Tr key={e.id}>
              <Table.Td style={{ whiteSpace: 'nowrap' }}>{fmtDateTime(e.at)}</Table.Td>
              <Table.Td>{e.operatorName}</Table.Td>
              <Table.Td>{actionLabel(e.action)}</Table.Td>
              {showClient && <Table.Td>{e.clientName ?? '—'}</Table.Td>}
              <Table.Td>
                {changeLines(e.changes).map((l) => <Code key={l} block={false} me={4} style={{ whiteSpace: 'normal' }}>{l}</Code>)}
                {e.reason && <Text fz="sm" mt={2}>Reason: {e.reason}</Text>}
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
