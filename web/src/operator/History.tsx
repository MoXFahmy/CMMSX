import { Group, Stack, Text } from '@mantine/core';
import type { HistoryMonth } from './clients';

const BAR = 'var(--mantine-color-gray-5)';

/** Bar heights as percentages of the largest value (a missing month, or all zeros, is 0). */
export function barHeights(values: (number | null)[]): number[] {
  const max = Math.max(0, ...values.map((v) => v ?? 0));
  return values.map((v) => (max === 0 || v == null ? 0 : Math.round((v / max) * 100)));
}

function Bars({ title, values, months }: { title: string; values: (number | null)[]; months: string[] }) {
  const heights = barHeights(values);
  return (
    <Stack gap={4}>
      <Text fz="sm" fw={500}>{title}</Text>
      <Group gap={4} align="flex-end" wrap="nowrap" role="img" aria-label={`${title}: ${months.map((m, i) => `${m} ${values[i] ?? 'no data'}`).join(', ')}`} style={{ height: 72 }}>
        {heights.map((h, i) => (
          <div key={months[i]} title={`${months[i]}: ${values[i] ?? 'no data'}`} style={{ flex: 1, minWidth: 0, height: `${Math.max(h, values[i] == null ? 0 : 3)}%`, background: BAR, borderRadius: 2 }} />
        ))}
      </Group>
      <Group gap={4} wrap="nowrap" aria-hidden>
        {months.map((m) => <Text key={m} fz={10} c="dimmed" ta="center" style={{ flex: 1, minWidth: 0 }}>{m.slice(5)}</Text>)}
      </Group>
    </Stack>
  );
}

/** Twelve months of users (office users and technicians, from each month's last daily count) and work orders created: neutral bars, no chart library. */
export function History({ months }: { months: HistoryMonth[] }) {
  const labels = months.map((m) => m.month);
  return (
    <Stack gap="md">
      <Bars title="Users (office and technicians)" values={months.map((m) => m.users)} months={labels} />
      <Bars title="Work orders created" values={months.map((m) => m.workOrders)} months={labels} />
      <Text c="dimmed" fz="xs">Month numbers shown under the bars, oldest first. A month without a daily count has no users bar.</Text>
    </Stack>
  );
}
