import type { ReactNode } from 'react';
import { Button, Card, Group, List, Stack, Text } from '@mantine/core';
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
    <Card data-help="list.bulk" p="xs" mb="sm" bg="var(--cmx-selected)">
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

/** One block of lines of a bulk answer: the first has no title; the qualification warnings (0.41.0) have their own, after the skipped and held rows. */
export type BulkSection = { title?: string; lines: string[] };

/** The first ten of a list as "number: text" lines, then "…and N more". */
function listed(t: TFunction, rows: { number: string }[], text: (r: never) => string): string[] {
  return [...rows.slice(0, 10).map((r) => `${r.number ? `${r.number}: ` : ''}${text(r as never)}`), ...(rows.length > 10 ? [t('list.andMore', { count: rows.length - 10 })] : [])];
}

/** What a bulk answer lists: the skipped rows and the rows put on hold, then, under a title of their own, the rows updated with a qualification warning. */
export function bulkSections(t: TFunction, r: BulkResult): BulkSection[] {
  const held = r.held ?? [];
  const warnings = r.warnings ?? [];
  const sections: BulkSection[] = [];
  if (r.skipped.length > 0 || held.length > 0) {
    sections.push({ lines: [...listed(t, r.skipped, (s: { reason: string }) => s.reason), ...listed(t, held, (h: { reason: string }) => `${t('safety.gate.putOnHold')} · ${heldReason(t, h.reason)}`)] });
  }
  if (warnings.length > 0) sections.push({ title: t('list.bulkWarned', { updated: r.updated }), lines: listed(t, warnings, (w: { reason: string }) => w.reason) });
  return sections;
}

/**
 * Says how many rows changed and, when some were skipped, put on hold or updated with a warning, which and why (the first ten of each), in one notice.
 * `title` replaces the count line for actions that say it their own way (a work group's assign).
 */
export function showBulkResult(t: TFunction, r: BulkResult, title?: string) {
  const sections = bulkSections(t, r);
  if (sections.length === 0) {
    notifications.show({ color: 'teal', message: title ?? t('list.bulkUpdated', { count: r.updated }), autoClose: 3000 });
    return;
  }
  const held = r.held ?? [];
  notifications.show({
    color: r.updated > 0 || held.length > 0 ? 'yellow' : 'red', autoClose: 12000,
    title: title ?? bulkTitle(t, r),
    message: (
      <Stack gap={4}>
        {sections.map((s, i) => (
          <div key={i}>
            {s.title && <Text fz="xs" fw={600}>{s.title}</Text>}
            <List size="xs" spacing={2}>{s.lines.map((line, j) => <List.Item key={j}>{line}</List.Item>)}</List>
          </div>
        ))}
      </Stack>
    ),
  });
}
