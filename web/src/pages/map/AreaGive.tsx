import { useState } from 'react';
import { Alert, Button, Checkbox, CloseButton, Group, List, ScrollArea, Select, Stack, Table, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { useEmployees } from '@/components/EmployeePicker';
import { bulkSections, type BulkResult } from '@/components/list';
import { useTeams } from '@/components/teams';
import { fmtDate, fmtNumber, notifyError } from '@/components/utils';
import { MAX_SELECTED } from '@/map/select';
import { useJobDetails } from './mapData';
import type { WorkFilters } from './mapList';

/**
 * 0.42.0 (§4): the jobs inside a drawn area, all ticked, given to one person or to one crew in one bulk change (POST /work-orders/bulk, the
 * 0.41.0 rules: blocked rows are skipped, warnings listed). Over 500 the give is refused, not cut short.
 */
export type AreaJob = { id: string; number: string; dueDate: string | null; assigned: boolean; overdue: boolean };

type Line = { id: string; number: string; reason: string };

/** One line per job, its warnings together in the order they came (a left-off person and a qualification are two entries; Task 9). */
export function groupWarnings(warnings: Line[]): Line[] {
  const byId = new Map<string, Line>();
  for (const w of warnings) {
    const seen = byId.get(w.id);
    if (seen) seen.reason = `${seen.reason} ${w.reason}`;
    else byId.set(w.id, { ...w });
  }
  return [...byId.values()];
}

/** "Gave {0} jobs to {1}." then the skipped and warning lines, as the work order list shows a bulk answer. */
export function GiveSummary({ result, name }: { result: BulkResult; name: string }) {
  const { t } = useTranslation();
  const sections = bulkSections(t, { ...result, warnings: groupWarnings(result.warnings ?? []) });
  const color = result.updated === 0 ? 'red' : sections.length > 0 ? 'yellow' : 'teal';
  return (
    <Alert color={color} p="xs" role="status">
      <Text fz="sm" fw={600}>{t('map.gave', { count: result.updated, n: fmtNumber(result.updated), name })}</Text>
      {sections.map((s, i) => (
        <div key={i}>
          {s.title && <Text fz="xs" fw={600} mt={4}>{s.title}</Text>}
          <List size="xs" spacing={2}>{s.lines.map((line, j) => <List.Item key={j}>{line}</List.Item>)}</List>
        </div>
      ))}
    </Alert>
  );
}

export function AreaGive({ jobs, siteId, filters, onGiven, onClose }: {
  jobs: AreaJob[]; siteId: string | null; filters: WorkFilters; onGiven: () => void; onClose: () => void;
}) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const tooMany = jobs.length > MAX_SELECTED;
  const details = useJobDetails(tooMany ? [] : jobs.map((j) => j.id), filters);
  const [unticked, setUnticked] = useState<Set<string>>(() => new Set());
  const [personId, setPersonId] = useState<string | null>(null);
  const [teamId, setTeamId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [given, setGiven] = useState<{ result: BulkResult; name: string } | null>(null);
  const { data: people } = useEmployees(siteId);
  const { data: teams } = useTeams(siteId, true);
  const ticked = jobs.filter((j) => !unticked.has(j.id)).map((j) => j.id);
  const canGive = can(P.woEdit) && !tooMany && ticked.length > 0 && !busy;

  const toggle = (id: string) => setUnticked((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });
  const give = async (change: { addAssigneeIds: string[] } | { addTeamId: string }, name: string) => {
    setBusy(true);
    try {
      const result = await post<BulkResult>('/work-orders/bulk', { ids: ticked, ...change });
      setGiven({ result, name });
      onGiven();
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  const person = people?.find((p) => p.id === personId);
  const team = teams?.find((x) => x.id === teamId);

  return (
    <Stack gap="xs">
      <Group justify="space-between" wrap="nowrap">
        <Text fw={600} fz="sm">{t('map.inArea', { count: jobs.length, n: fmtNumber(jobs.length) })}</Text>
        <CloseButton size="sm" onClick={onClose} aria-label={t('common.close')} />
      </Group>
      {given && <GiveSummary result={given.result} name={given.name} />}
      {tooMany ? <Text fz="sm" c="red">{t('map.tooMany')}</Text> : (
        <ScrollArea.Autosize mah={260} type="auto">
          <Table fz="xs" verticalSpacing={4} horizontalSpacing={6}>
            <Table.Tbody>
              {jobs.map((j) => {
                const d = details.get(j.id);
                const due = j.dueDate ?? d?.dueDate ?? null;
                return (
                  <Table.Tr key={j.id}>
                    <Table.Td w={28}><Checkbox size="xs" checked={!unticked.has(j.id)} onChange={() => toggle(j.id)} aria-label={j.number} /></Table.Td>
                    <Table.Td>
                      <Text fz="xs" fw={600} truncate>{j.number}{d?.title ? ` · ${d.title}` : ''}</Text>
                      <Text fz="xs" c="dimmed" truncate>
                        {[d?.assetNumber, due && fmtDate(due), d?.assignees.join(', ')].filter(Boolean).join(' · ')}
                      </Text>
                    </Table.Td>
                  </Table.Tr>
                );
              })}
            </Table.Tbody>
          </Table>
        </ScrollArea.Autosize>
      )}
      <Group gap="xs" wrap="nowrap" align="flex-end">
        <Select data-help="map.give-who" size="xs" flex={1} searchable clearable placeholder={t('wo.filterAssignee')} value={personId} onChange={setPersonId}
          data={(people ?? []).map((p) => ({ value: p.id, label: p.fullName }))} />
        <Button data-help="map.give-person" size="xs" disabled={!canGive || !personId} loading={busy}
          onClick={() => person && give({ addAssigneeIds: [person.id] }, person.fullName)}>{t('map.giveToPerson')}</Button>
      </Group>
      <Group gap="xs" wrap="nowrap" align="flex-end">
        <Select size="xs" flex={1} searchable clearable placeholder={t('teams.team')} value={teamId} onChange={setTeamId}
          data={(teams ?? []).map((x) => ({ value: x.id, label: x.leadName ? `${x.name} · ${t('map.lead', { name: x.leadName })}` : x.name }))} />
        <Button data-help="map.give-crew" size="xs" disabled={!canGive || !teamId} loading={busy}
          onClick={() => team && give({ addTeamId: team.id }, team.name)}>{t('map.giveToCrew')}</Button>
      </Group>
    </Stack>
  );
}
