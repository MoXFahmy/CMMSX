import type { ReactNode } from 'react';
import { Button, Card, Group, List, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { heldReason } from '@/components/heldReason';
import type { BulkResult } from './types';

/** Rows a bulk action can take at once (the server's limit). */
export const BULK_MAX = 500;

/** The bar above a list while rows are ticked: the count, the actions and "Clear selection". */
export function BulkBar({ count, onClear, children }: { count: number; onClear: () => void; children: ReactNode }) {
  const { t } = useTranslation();
  if (count === 0) return null;
  return (
    <Card p="xs" mb="sm" bg="var(--cmx-selected)">
      <Group gap="xs">
        <Text fz="sm" fw={600} ms="xs">{t('common.selected', { count })}</Text>
        {count > BULK_MAX ? <Text fz="sm" c="red">{t('list.tooMany', { max: BULK_MAX })}</Text> : children}
        <Button size="xs" variant="subtle" onClick={onClear}>{t('list.clearSelection')}</Button>
      </Group>
    </Card>
  );
}

/** The answer's title: how many changed, with how many were skipped, or else how many were put on hold. */
export function bulkTitle(t: TFunction, r: BulkResult): string {
  const held = r.held ?? [];
  if (r.skipped.length > 0) return t('list.bulkPartly', { updated: r.updated, skipped: r.skipped.length });
  return held.length > 0 ? t('list.bulkHeld', { updated: r.updated, held: held.length }) : t('list.bulkUpdated', { count: r.updated });
}

/** Says how many rows changed and, when some were skipped or put on hold, which and why (the first ten of each). */
export function showBulkResult(t: TFunction, r: BulkResult) {
  const held = r.held ?? [];
  if (r.skipped.length === 0 && held.length === 0) {
    notifications.show({ color: 'teal', message: t('list.bulkUpdated', { count: r.updated }), autoClose: 3000 });
    return;
  }
  notifications.show({
    color: r.updated > 0 || held.length > 0 ? 'yellow' : 'red', autoClose: 12000,
    title: bulkTitle(t, r),
    message: (
      <List size="xs" spacing={2}>
        {r.skipped.slice(0, 10).map((s) => <List.Item key={s.id}>{s.number ? `${s.number}: ` : ''}{s.reason}</List.Item>)}
        {r.skipped.length > 10 && <List.Item>{t('list.andMore', { count: r.skipped.length - 10 })}</List.Item>}
        {held.slice(0, 10).map((h) => <List.Item key={h.id}>{h.number ? `${h.number}: ` : ''}{t('safety.gate.putOnHold')} · {heldReason(t, h.reason)}</List.Item>)}
        {held.length > 10 && <List.Item>{t('list.andMore', { count: held.length - 10 })}</List.Item>}
      </List>
    ),
  });
}
