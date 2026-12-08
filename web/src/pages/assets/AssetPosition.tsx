import { Button, Card, Group, Stack, Text, Title } from '@mantine/core';
import { IconMapPin } from '@tabler/icons-react';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import type { AssetDetail } from '@/api/types';
import { fmtDate } from '@/components/utils';
import { isPosition } from '@/map/geo';
import { isLinear } from '@/map/chainage';
import { inheritedLine, positionLine, roughNote } from '@/map/position';
import { AlongTheLine } from './AlongTheLine';

/**
 * 0.42.0 (§2, §7): an asset's position on its page (how it was set, or where it is taken from), Show on map, and for a linear asset the
 * "Along the line" strip. Shown only with maps on, and nothing when the asset has no point at all.
 */
export function AssetPosition({ a }: { a: AssetDetail }) {
  const { t } = useTranslation();
  const own = isPosition(a.latitude, a.longitude);
  const point = a.position;
  const linear = isLinear(a);
  if (!point && !own && !linear) return null;
  // An own position says how it was set; one taken from a parent asset, place or site says where from; a linear asset's first line point is its own.
  const line = own || (point && point.src <= 3) ? positionLine(a, t, fmtDate) : point ? inheritedLine(point.from ?? '', t) : null;
  const rough = own ? roughNote(a, t) : null;
  return (
    <>
      {(point || own) && (
        <Card>
          <Group justify="space-between" align="flex-start" wrap="nowrap">
            <Stack gap={2}>
              <Title order={5}>{t('map.position')}</Title>
              <Text fz="sm" data-testid="position-line">{line}</Text>
              {rough && <Text fz="xs" c="dimmed">{rough}</Text>}
            </Stack>
            <Button data-help="asset.page.map" component={Link} to={`/map?assetId=${a.id}`} variant="default" size="xs" leftSection={<IconMapPin size={14} />}>{t('map.showOnMap')}</Button>
          </Group>
        </Card>
      )}
      {linear && <AlongTheLine assetId={a.id} />}
    </>
  );
}
