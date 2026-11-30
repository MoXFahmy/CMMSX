import { Alert, Card, Loader, Select } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { PageHeader } from '@/components/PageHeader';
import { operatorApi, errorText } from './api';
import { logKey, type LogEntry } from './clients';
import { LogTable } from './LogTable';

const SIZES = [{ value: '100', label: 'Latest 100' }, { value: '250', label: 'Latest 250' }, { value: '500', label: 'Latest 500' }];

/** The operator log: everything every operator did, newest first. */
export function LogPage() {
  const [take, setTake] = useState('100');
  const q = useQuery({ queryKey: [...logKey(), take], queryFn: () => operatorApi<LogEntry[]>(`/log?take=${take}`) });
  return (
    <>
      <PageHeader title="Log" subtitle="Everything operators did in the console." actions={<Select aria-label="How many entries" w={140} data={SIZES} value={take} onChange={(v) => v && setTake(v)} allowDeselect={false} />} />
      <Card withBorder p="md">
        {q.isLoading ? <Loader size="sm" /> : q.isError ? <Alert color="red">{errorText(q.error)}</Alert> : <LogTable entries={q.data ?? []} />}
      </Card>
    </>
  );
}
