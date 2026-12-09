import { useMemo, useState } from 'react';
import { Select } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useQuery } from '@tanstack/react-query';
import { get } from '@/api/client';
import type { Paged, WorkOrderListItem } from '@/api/types';

/** The lookup's request: open, in progress or on hold, newest first, and at one site when asked (0.41.0: a tool's checkout only takes a job at its own site). */
export const workOrderLookup = (search: string, siteId?: string | null) => ({
  queryKey: ['wo-lookup', search, siteId ?? null] as const,
  params: { search, status: ['Open', 'InProgress', 'OnHold'], pageSize: 20, sort: 'createdAt', dir: 'desc', siteId: siteId ?? undefined },
});

/** Picks an open work order (open, in progress or on hold), at one site when `siteId` is given. */
export function WorkOrderPicker({ value, onChange, label, initial, error, required, placeholder, siteId, helpProps }: {
  value: string | null; onChange: (v: string | null) => void; label?: string; initial?: { id: string; number: string; title?: string } | null;
  error?: React.ReactNode; required?: boolean; placeholder?: string; siteId?: string | null;
  /** The help anchor of the box, passed by the screen as an object with one data-help key (0.46.0). */
  helpProps?: { 'data-help'?: string };
}) {
  const [search, setSearch] = useState('');
  const [debounced] = useDebouncedValue(search, 250);
  const { data } = useQuery({
    queryKey: workOrderLookup(debounced, siteId).queryKey,
    queryFn: () => get<Paged<WorkOrderListItem>>('/work-orders', workOrderLookup(debounced, siteId).params),
  });
  const options = useMemo(() => {
    const list = (data?.items ?? []).map((w) => ({ value: w.id, label: `${w.number} · ${w.title}${w.assetNumber ? ` (${w.assetNumber})` : ''}` }));
    if (initial && !list.some((o) => o.value === initial.id)) list.unshift({ value: initial.id, label: `${initial.number}${initial.title ? ` · ${initial.title}` : ''}` });
    return list;
  }, [data, initial]);
  return <Select {...helpProps} label={label} placeholder={placeholder} data={options} value={value} onChange={onChange} searchable clearable required={required}
    searchValue={search} onSearchChange={setSearch} filter={({ options: o }) => o} error={error} nothingFoundMessage="—" />;
}
