import { useState } from 'react';
import { useDebouncedValue } from '@mantine/hooks';
import { ActionIcon, Card, Group, NumberInput, Select, Stack, Table, Text, Title } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconTrash } from '@tabler/icons-react';
import { get } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { fmtMoney } from '@/components/utils';
import { MAX_PLANNED_HOURS, MAX_TOOL_LINES, MAX_TOOL_QUANTITY, toolLineCost, toolLookupParams, toolPartChoices, type ToolLine } from '@/pages/people/qualifications';

type ToolPart = { id: string; partNumber: string; name: string };

/**
 * A template's tools (0.41.0): the tool parts the job needs, how many, and the hours each is planned to be used. The planned cost is the hours
 * at the part's hourly charge; a line just added shows it once the template has been saved (the server works it out). Tool parts to pick from
 * are those marked as tools (with or without units), so choosing needs inventory.view; lines already on the template stay editable without it.
 */
export function TemplateTools({ value, onChange, editable, currency, error }: { value: ToolLine[]; onChange: (lines: ToolLine[]) => void; editable: boolean; currency: string; error?: string }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [search, setSearch] = useState('');
  const [debounced] = useDebouncedValue(search, 250);
  // The lookup answers at most 30 parts, so what is typed goes to the server: any tool part can be found.
  const { data: units } = useQuery({ queryKey: ['parts', 'lookup', 'tool', debounced], queryFn: () => get<ToolPart[]>('/parts/lookup', toolLookupParams(debounced)), enabled: editable && can(P.inventoryView) });
  const patch = (i: number, p: Partial<ToolLine>) => onChange(value.map((l, j) => (j === i ? { ...l, ...p } : l)));
  const total = value.reduce((a, l) => a + (toolLineCost(l) ?? 0), 0);
  const choices = toolPartChoices(units, value.map((l) => l.partId));
  if (!editable && value.length === 0) return null;
  return (
    <Card data-help="pm.template.tools"><Stack gap={4}>
      <Title order={5}>{t('qual.tpl.tools')}{value.some((l) => l.rate !== null) && ` · ${fmtMoney(total, currency)}`}</Title>
      <Text fz="xs" c="dimmed">{t('qual.tpl.toolsHint')}</Text>
      {value.length === 0 ? <Text fz="sm" c="dimmed">{t('qual.tpl.noTools')}</Text> : (
        <Table.ScrollContainer minWidth={520}>
          <Table verticalSpacing={4}>
            <Table.Thead><Table.Tr>
              <Table.Th>{t('qual.tpl.tool')}</Table.Th><Table.Th w={110}>{t('qual.tpl.quantity')}</Table.Th><Table.Th w={140}>{t('qual.tpl.plannedHours')}</Table.Th>
              <Table.Th ta="end">{t('qual.tpl.rate')}</Table.Th><Table.Th ta="end">{t('qual.tpl.plannedCost')}</Table.Th><Table.Th w={36} />
            </Table.Tr></Table.Thead>
            <Table.Tbody>{value.map((l, i) => {
              const cost = toolLineCost(l);
              return (
                <Table.Tr key={l.partId}>
                  <Table.Td><Text fz="sm" lineClamp={1}>{l.label}</Text></Table.Td>
                  <Table.Td><NumberInput size="xs" min={1} max={MAX_TOOL_QUANTITY} allowDecimal={false} readOnly={!editable} aria-label={t('qual.tpl.quantity')} value={l.quantity} onChange={(v) => patch(i, { quantity: v === '' ? '' : Number(v) })} /></Table.Td>
                  <Table.Td><NumberInput size="xs" min={0} max={MAX_PLANNED_HOURS} decimalScale={2} readOnly={!editable} aria-label={t('qual.tpl.plannedHours')} value={l.plannedHours} onChange={(v) => patch(i, { plannedHours: v === '' ? '' : Number(v) })} /></Table.Td>
                  <Table.Td ta="end"><Text fz="sm">{l.rate === null ? '—' : fmtMoney(l.rate, currency)}</Text></Table.Td>
                  <Table.Td ta="end"><Text fz="sm">{cost === null ? '—' : fmtMoney(cost, currency)}</Text></Table.Td>
                  <Table.Td>{editable && <ActionIcon variant="subtle" color="red" size="sm" aria-label={t('common.delete')} onClick={() => onChange(value.filter((_, j) => j !== i))}><IconTrash size={14} /></ActionIcon>}</Table.Td>
                </Table.Tr>
              );
            })}</Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
      {editable && can(P.inventoryView) && (value.length < MAX_TOOL_LINES
        ? <Select placeholder={t('qual.tpl.addTool')} searchable clearable data={choices} value={null} nothingFoundMessage={t('common.noRecords')} searchValue={search} onSearchChange={setSearch} filter={({ options }) => options}
          onChange={(id) => { const c = choices.find((x) => x.value === id); if (c) { onChange([...value, { partId: c.value, label: c.label, quantity: 1, plannedHours: '', rate: null }]); setSearch(''); } }} />
        : <Group><Text fz="xs" c="dimmed">{t('qual.tpl.toolsMax', { n: MAX_TOOL_LINES })}</Text></Group>)}
      {error && <Text fz="xs" c="red">{error}</Text>}
    </Stack></Card>
  );
}
