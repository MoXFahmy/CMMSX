import { Card, Group, Stack, Text, Title } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { fmtZoned, useOrgTime } from '@/components/zoned';
import { fmtNumber } from '@/components/utils';
import { dateLocale } from '@/language';

/** 0.42.0: one check-in: when, who, how far from the job. Never a position (the server keeps none). */
export type CheckIn = { id: string; at: string; employeeName: string; distanceM: number; accuracyM: number | null; near: boolean; pointSource: string };

/** The time of day in the organization's zone ("09:12"); an unknown zone reads in the browser's own. */
export function timeIn(at: string, zone: string | undefined, locale: string = dateLocale()): string {
  const options: Intl.DateTimeFormatOptions = { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' };
  try { return new Intl.DateTimeFormat(locale, { ...options, timeZone: zone }).format(new Date(at)); }
  catch { return new Intl.DateTimeFormat(locale, options).format(new Date(at)); }
}

/** The list a job shows under "Check-ins"; nothing at all while it is empty. */
export function CheckInList({ items, zone }: { items: CheckIn[]; zone: string | undefined }) {
  const { t } = useTranslation();
  if (items.length === 0) return null;
  return (
    <Card>
      <Title order={5} mb="xs">{t('map.checkIns')}</Title>
      <Stack gap={6}>
        {items.map((c) => (
          <Group key={c.id} gap="xs" justify="space-between" wrap="nowrap" align="baseline">
            <Text fz="sm" fw={500}>{c.employeeName}</Text>
            {/* The title is the full moment in the organization's zone. */}
            <Text fz="sm" c="dimmed" title={fmtZoned(c.at, zone)}>{t('map.checkedIn', { time: timeIn(c.at, zone), n: fmtNumber(Math.round(c.distanceM)) })}</Text>
          </Group>
        ))}
      </Stack>
    </Card>
  );
}

/** A job's check-ins, newest first, as `GET /work-orders/{id}/check-ins` answers them (whether or not maps are on). */
export function CheckIns({ workOrderId }: { workOrderId: string }) {
  const { zone } = useOrgTime();
  const { data } = useQuery({ queryKey: ['work-order', workOrderId, 'check-ins'], queryFn: () => get<CheckIn[]>(`/work-orders/${workOrderId}/check-ins`) });
  return <CheckInList items={data ?? []} zone={zone} />;
}
