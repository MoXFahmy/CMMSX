import { Alert, Anchor, Badge, Button, Card, Chip, Group, TextInput, Text } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { IconPlus, IconSearch } from '@tabler/icons-react';
import { useQuery } from '@tanstack/react-query';
import { DataTable, type DataTableSortStatus } from 'mantine-datatable';
import { useMemo, useState } from 'react';
import { Link } from 'react-router';
import { PageHeader } from '@/components/PageHeader';
import { StatusChip } from '@/components/StatusChip';
import { operatorApi, errorText } from './api';
import { CLIENTS_KEY, FILTERS, filterClients, fmtDate, fmtDateTime, formatBytes, seatCell, sortClients, stateChip, type ClientFilter, type ClientRow, type SortKey } from './clients';
import { NewClientModal } from './NewClientModal';
import { useOperator } from './ui';

const money = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 2 });
const dash = (v: number | null) => (v == null ? '—' : String(v));

/** The clients: every organization with its plan, state, seats against its limits, and the latest usage; filtered, searched and sorted here. */
export function ClientsPage() {
  const me = useOperator();
  const q = useQuery({ queryKey: CLIENTS_KEY, queryFn: () => operatorApi<ClientRow[]>('/clients') });
  const [filter, setFilter] = useState<ClientFilter>('all');
  const [search, setSearch] = useState('');
  const [sort, setSort] = useState<DataTableSortStatus<ClientRow>>({ columnAccessor: 'name', direction: 'asc' });
  const [creating, { open, close }] = useDisclosure();
  const rows = q.data ?? [];

  const shown = useMemo(() => {
    const text = search.trim().toLowerCase();
    const found = filterClients(rows, filter).filter((r) => !text || r.name.toLowerCase().includes(text) || r.slug.toLowerCase().includes(text));
    return sortClients(found, sort.columnAccessor as SortKey, sort.direction);
  }, [rows, filter, search, sort]);

  const col = (accessor: SortKey, title: string, render?: (r: ClientRow) => React.ReactNode, extra: object = {}) => ({ accessor, title, sortable: true, render, ...extra });

  return (
    <>
      <PageHeader title="Clients" subtitle="Every organization, its plan and how it is using CMX."
        actions={me?.role === 'Owner' && <Button leftSection={<IconPlus size={16} />} onClick={open}>New client</Button>} />
      <Card withBorder p={0}>
        <Group p="md" justify="space-between" wrap="wrap" gap="sm">
          <Chip.Group multiple={false} value={filter} onChange={(v) => setFilter(v as ClientFilter)}>
            <Group gap="xs" role="group" aria-label="Filter clients">
              {FILTERS.map((f) => <Chip key={f.value} value={f.value} size="xs" variant="outline">{f.label}{f.value !== 'all' && q.data ? ` (${filterClients(rows, f.value).length})` : ''}</Chip>)}
            </Group>
          </Chip.Group>
          <TextInput placeholder="Search by name" aria-label="Search clients" leftSection={<IconSearch size={14} />} value={search} onChange={(e) => setSearch(e.currentTarget.value)} w={{ base: '100%', sm: 240 }} />
        </Group>
        {q.isError && <Alert color="red" m="md" mt={0}>{errorText(q.error)}</Alert>}
        <DataTable<ClientRow> minHeight={160} fetching={q.isFetching} records={shown} idAccessor="id" noRecordsText={q.isLoading ? 'Loading…' : 'No clients match.'}
          sortStatus={sort} onSortStatusChange={setSort} verticalSpacing="xs"
          columns={[
            col('name', 'Name', (r) => <Anchor component={Link} to={`/operator/clients/${r.id}`} fw={500}>{r.name}</Anchor>),
            col('kind', 'Kind'),
            col('state', 'State', (r) => { const c = stateChip(r.state); return <Group gap={6} wrap="nowrap"><StatusChip tone={c.tone} label={c.label} />{r.setup && <StatusChip tone="waiting" label="Being set up" />}</Group>; }),
            col('endsOn', 'Ends on', (r) => fmtDate(r.endsOn)),
            col('office', 'Office users', (r) => <Group gap={6} wrap="nowrap">{seatCell(r.office, r.officeLimit)}{r.officeLimit != null && r.office > r.officeLimit && <Badge color="red" variant="light" size="xs">Over</Badge>}</Group>),
            col('technicians', 'Technicians', (r) => <Group gap={6} wrap="nowrap">{seatCell(r.technicians, r.technicianLimit)}{r.technicianLimit != null && r.technicians > r.technicianLimit && <Badge color="red" variant="light" size="xs">Over</Badge>}</Group>),
            col('requesters', 'Requesters'),
            col('activePeople30', 'Active (30 days)', (r) => dash(r.activePeople30)),
            col('lastSignInAt', 'Last sign-in', (r) => fmtDateTime(r.lastSignInAt)),
            col('storageBytes', 'Storage', (r) => formatBytes(r.storageBytes)),
            col('workOrders30', 'Work orders (30 days)', (r) => dash(r.workOrders30)),
            col('aiActionsMonth', 'AI this month', (r) => (r.aiActionsMonth == null ? '—' : `${r.aiActionsMonth} · ${money.format(r.aiCostMonth ?? 0)}`)),
          ]} />
        {q.data && <Text c="dimmed" fz="xs" p="sm">{shown.length} of {rows.length} clients. Usage figures are from the latest daily count.</Text>}
      </Card>
      {me?.role === 'Owner' && <NewClientModal opened={creating} onClose={close} />}
    </>
  );
}
