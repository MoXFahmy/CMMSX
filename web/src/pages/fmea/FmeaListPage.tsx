import { useState } from 'react';
import { Anchor, Badge, Group, Loader, Select, Stack, Table, Text, TextInput, Tooltip } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { helpFirst } from '@/help/shell/anchor';
import { IconSearch } from '@tabler/icons-react';
import { get } from '@/api/client';
import type { FmeaCategoryRow } from '@/api/types';
import { PageHeader } from '@/components/PageHeader';
import { fmtNumber } from '@/components/utils';
import { RpnChip, SevereFlag } from './ModesTable';

/** The failure modes page (0.39.0): every active asset category with how bad its worst failure mode is, how many are High or Severity 9+, and how many tasks became templates. */
export function FmeaListPage() {
  const { t } = useTranslation();
  const [search, setSearch] = useState('');
  const [sort, setSort] = useState<'rpn' | 'name'>('rpn');
  const [term] = useDebouncedValue(search.trim(), 250);
  const { data, isLoading, isError } = useQuery({
    queryKey: ['fmea-categories', term, sort],
    queryFn: () => get<FmeaCategoryRow[]>('/failure-modes/categories', { search: term, sort }),
  });
  return (
    <>
      <PageHeader title={t('fmea.title')} subtitle={t('fmea.subtitle')} />
      <Stack gap="md">
        <Group gap="sm" wrap="wrap">
          <TextInput data-help="fmea.list.search" placeholder={t('fmea.search')} aria-label={t('fmea.search')} leftSection={<IconSearch size={16} />} value={search} onChange={(e) => setSearch(e.currentTarget.value)}
            w={{ base: '100%', xs: 280 }} />
          <Select aria-label={t('fmea.sort')} allowDeselect={false}
            renderOption={({ option }) => (option.value === 'rpn' ? <Tooltip label={t('fmea.rpnTip')} multiline w={260} withArrow><span>{option.label}</span></Tooltip> : <span>{option.label}</span>)} w={{ base: '100%', xs: 220 }} value={sort} onChange={(v) => setSort(v === 'name' ? 'name' : 'rpn')}
            data={[{ value: 'rpn', label: `${t('fmea.sort')}: ${t('fmea.sortRpn')}` }, { value: 'name', label: `${t('fmea.sort')}: ${t('fmea.sortName')}` }]} />
        </Group>
        {isLoading && <Loader size="sm" />}
        {isError && <Text c="red">{t('fmea.loadFailed')}</Text>}
        {data && data.length === 0 && <Text c="dimmed">{t('fmea.noCategories')}</Text>}
        {data && data.length > 0 && <CategoriesTable rows={data} />}
      </Stack>
    </>
  );
}

/** One line per category; the name opens the category's FMEA. */
export function CategoriesTable({ rows }: { rows: FmeaCategoryRow[] }) {
  const { t } = useTranslation();
  return (
    <Table.ScrollContainer minWidth={720}>
      <Table highlightOnHover verticalSpacing="xs">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('fmea.category')}</Table.Th>
            <Table.Th ta="end">{t('fmea.modes')}</Table.Th>
            <Table.Th ta="center"><Tooltip label={t('fmea.rpnTip')} multiline w={260} withArrow><span>{t('fmea.highest')}</span></Tooltip></Table.Th>
            <Table.Th ta="end">{t('fmea.highCount')}</Table.Th>
            <Table.Th ta="end">{t('fmea.severe')}</Table.Th>
            <Table.Th ta="end">{t('fmea.tasksAdopted')}</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((c, ci) => (
            <Table.Tr key={c.id}>
              <Table.Td>
                <Anchor {...helpFirst(ci, 'fmea.list.first')} component={Link} to={`/failure-modes/${c.id}`} fw={500}>{c.name}</Anchor>
                <Text fz="xs" c="dimmed">{c.code}</Text>
              </Table.Td>
              <Table.Td ta="end">{fmtNumber(c.modes)}</Table.Td>
              <Table.Td ta="center">{c.highestRpn !== null && c.highestBand !== null ? <RpnChip rpn={c.highestRpn} band={c.highestBand} /> : <Text c="dimmed" component="span">{t('fmea.noneYet')}</Text>}</Table.Td>
              <Table.Td ta="end">{c.high > 0 ? <Badge color="red" variant="light">{fmtNumber(c.high)}</Badge> : fmtNumber(c.high)}</Table.Td>
              <Table.Td ta="end">{c.severe > 0 ? <Group gap={6} justify="flex-end" wrap="nowrap"><SevereFlag /><Text component="span">{fmtNumber(c.severe)}</Text></Group> : fmtNumber(c.severe)}</Table.Td>
              <Table.Td ta="end">{c.tasks === 0 ? '—' : `${c.tasksAdopted} / ${c.tasks}`}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
