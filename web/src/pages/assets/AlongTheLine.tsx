import { Card, DEFAULT_THEME, Group, Text, Title, Tooltip } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { formatKm, segment } from '@/map/chainage';
import { stripLayout } from './strip';

/**
 * 0.42.0 (§7): "Along the line": the open and recently closed work and requests of a linear asset on a bar from its start to its end, a tick
 * for a point defect and a bar for a stretch. Open ones are red, work closed in the last 12 months is grey. The bar runs left to right in
 * both languages (C16); hover says the number, title and chainage; a click opens the work order (a request has no page of its own: its list).
 */
export type DefectItem = [kind: 'workOrder' | 'request', id: string, number: string, title: string, fromKm: number, toKm: number | null, status: string, closed: boolean];
export type Defects = { startKm: number | null; endKm: number | null; items: DefectItem[] };

const c = DEFAULT_THEME.colors;
const OPEN = c.red[7];
const CLOSED = c.gray[6];

/** "WO-2 · Patch · 3.100–3.400 km (300 m)" / "WO-1 · Leak · At 7.250 km". */
export function itemTitle([, , number, title, fromKm, toKm]: DefectItem, t: TFunction): string {
  const s = toKm == null ? null : segment(fromKm, toKm);
  const where = s ? t('map.segmentKm', { from: s.from, to: s.to, m: s.metres }) : t('map.atKm', { km: formatKm(fromKm) });
  return `${number} · ${title} · ${where}`;
}

/** Where a defect opens: the work order's page, or the request opened in the requests list (final review F10, as AssetDowntime links it). */
export const hrefOf = ([kind, id]: DefectItem) => (kind === 'workOrder' ? `/work-orders/${id}` : `/work-requests?open=${encodeURIComponent(id)}`);

export function AlongTheLine({ assetId }: { assetId: string }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['asset', assetId, 'defects'], queryFn: () => get<Defects>(`/assets/${assetId}/defects`) });
  if (!data || data.startKm == null || data.endKm == null) return null;
  const bars = stripLayout(data.startKm, data.endKm, data.items.map((item) => ({ item, fromKm: item[4], toKm: item[5], closed: item[7] })))
    .map((b) => ({ ...b, item: b.item.item }));
  return (
    <Card>
      <Title order={5} mb="sm">{t('map.alongTheLine')}</Title>
      <div dir="ltr">
        <div style={{ position: 'relative', height: 28, background: c.gray[1], borderRadius: 4, border: `1px solid ${c.gray[3]}` }}>
          {bars.map(({ item, leftPct, widthPct, closed }) => {
            const label = itemTitle(item, t);
            return (
              <Tooltip key={`${item[0]}-${item[1]}`} label={label} withArrow>
                <Link to={hrefOf(item)} aria-label={label}
                  style={{ position: 'absolute', top: 2, bottom: 2, left: `${leftPct}%`, width: widthPct == null ? 4 : `${widthPct}%`, minWidth: widthPct == null ? 4 : 6,
                    marginInlineStart: widthPct == null ? -2 : 0, borderRadius: 2, background: closed ? CLOSED : OPEN }} />
              </Tooltip>
            );
          })}
        </div>
        <Group justify="space-between" mt={4}>
          <Text fz="xs" c="dimmed">{t('map.km', { n: formatKm(data.startKm) })}</Text>
          <Text fz="xs" c="dimmed">{t('map.km', { n: formatKm(data.endKm) })}</Text>
        </Group>
      </div>
      <Group gap="md" mt="xs">
        <Group gap={6}><span style={{ width: 10, height: 10, borderRadius: 2, background: OPEN, display: 'inline-block' }} /><Text fz="xs" c="dimmed">{t('map.openDefect')}</Text></Group>
        <Group gap={6}><span style={{ width: 10, height: 10, borderRadius: 2, background: CLOSED, display: 'inline-block' }} /><Text fz="xs" c="dimmed">{t('map.closedLast12')}</Text></Group>
        {bars.length === 0 && <Text fz="xs" c="dimmed">{t('map.noDefects')}</Text>}
      </Group>
    </Card>
  );
}
