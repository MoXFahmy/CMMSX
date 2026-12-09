import { useState } from 'react';
import { ActionIcon, Badge, Button, Card, Group, Table, Tabs, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconEdit, IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get } from '@/api/client';
import type { PermitTypeRow } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { ActiveChip } from '@/components/ActiveChip';
import { TranslateButton } from '@/components/TranslateButton';
import { pick } from '@/components/bilingual';
import { confirmDelete } from '@/components/confirm';
import { notifyError } from '@/components/utils';
import { HazardsTab } from './HazardsTab';
import { IsolationPointsTab } from './IsolationPointsTab';
import { PermitTypeEditor } from './PermitTypeEditor';
import { StandardListButton } from './StandardListButton';
import { gasLimitLabel } from './safety';

const MAX_TYPES = 30;

/** Settings › Permits and safety (0.40.0), for people with permits.manage: permit types, hazards and isolation points. */
export function SafetySettings() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const editable = can(P.permitsManage);
  const [tab, setTab] = useState<string | null>('types');
  return (
    <Tabs value={tab} onChange={setTab} keepMounted={false}>
      <Tabs.List data-help="settings.safety.tabs" mb="md">
        <Tabs.Tab data-help="settings.safety.tab-types" value="types">{t('safety.tabs.types')}</Tabs.Tab>
        <Tabs.Tab data-help="settings.safety.tab-hazards" value="hazards">{t('safety.tabs.hazards')}</Tabs.Tab>
        <Tabs.Tab data-help="settings.safety.tab-points" value="points">{t('safety.tabs.points')}</Tabs.Tab>
      </Tabs.List>
      <Tabs.Panel value="types"><PermitTypesTab editable={editable} /></Tabs.Panel>
      <Tabs.Panel value="hazards"><HazardsTab editable={editable} /></Tabs.Panel>
      <Tabs.Panel value="points"><IsolationPointsTab editable={editable} /></Tabs.Panel>
    </Tabs>
  );
}

/** The permit types: when each needs approval, its longest validity and its gas limits. */
function PermitTypesTab({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['permit-types'], queryFn: () => get<PermitTypeRow[]>('/permit-types') });
  const rows = data ?? [];
  const [editing, setEditing] = useState<PermitTypeRow | 'new' | null>(null);
  const refresh = () => qc.invalidateQueries({ queryKey: ['permit-types'] });
  return (
    <Card>
      <Group justify="space-between" mb="xs" wrap="wrap">
        <div><Title order={5}>{t('safety.types.title')}</Title><Text fz="sm" c="dimmed">{t('safety.types.hint', { count: rows.length, max: MAX_TYPES })}</Text></div>
        {editable && <Group gap="xs">
          <StandardListButton />
          <TranslateButton list="permit-types" refresh={[['permit-types']]} />
          <Button data-help="settings.safety.type-new" size="xs" leftSection={<IconPlus size={14} />} disabled={rows.length >= MAX_TYPES} onClick={() => setEditing('new')}>{t('safety.types.new')}</Button>
        </Group>}
      </Group>
      <Table.ScrollContainer minWidth={620}>
        <Table striped>
          <Table.Thead><Table.Tr>
            <Table.Th>{t('common.code')}</Table.Th><Table.Th>{t('common.name')}</Table.Th><Table.Th>{t('safety.types.maxValidityShort')}</Table.Th>
            <Table.Th>{t('safety.types.approval')}</Table.Th><Table.Th>{t('safety.types.gasTest')}</Table.Th><Table.Th />
          </Table.Tr></Table.Thead>
          <Table.Tbody>
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={6}><Text fz="sm" c="dimmed">{t('safety.types.none')}</Text></Table.Td></Table.Tr>}
            {rows.map((r) => (
              <Table.Tr key={r.id}>
                <Table.Td><Text fz="sm" fw={600}>{r.code}</Text></Table.Td>
                <Table.Td><Group gap={6}><Text fz="sm">{pick(r.name, r.nameAr)}</Text>{!r.isActive && <ActiveChip active={false} />}</Group></Table.Td>
                <Table.Td><Text fz="sm">{t('safety.types.hours', { count: r.maxValidityHours })}</Text></Table.Td>
                <Table.Td>{r.needsApproval ? <Badge variant="light" size="sm">{t('safety.types.needsApproval')}</Badge> : <Text fz="sm" c="dimmed">{t('safety.types.noApproval')}</Text>}</Table.Td>
                <Table.Td>{r.gasTestRequired
                  ? <Text fz="xs">{r.gasReadings.map((g) => `${pick(g.name, g.nameAr)} ${gasLimitLabel(g)}`.trim()).join(' · ')}</Text>
                  : <Text fz="sm" c="dimmed">{t('safety.types.noGasTest')}</Text>}</Table.Td>
                <Table.Td>{editable && <Group gap={4} justify="flex-end" wrap="nowrap">
                  <ActionIcon variant="subtle" aria-label={t('common.edit')} onClick={() => setEditing(r)}><IconEdit size={16} /></ActionIcon>
                  <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => confirmDelete(pick(r.name, r.nameAr), async () => {
                    try { await del(`/permit-types/${r.id}`); await refresh(); } catch (e) { notifyError(e); } }, t('safety.types.deleteBody'))}><IconTrash size={16} /></ActionIcon>
                </Group>}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {editing && <PermitTypeEditor editing={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
    </Card>
  );
}
