import { Button, Group, Input, NumberInput, SimpleGrid, Stack, Text, Tooltip } from '@mantine/core';
import { IconInfoCircle } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';

/**
 * 0.42.0 (§5): under a work order's or request's place. **Chainage (km)** From and To for a linear asset (the caller shows nothing for any
 * other), and the spot tapped on the map as "Marked on the map" with **Remove**.
 */
export function SpotFields({ linear, from, to, onFrom, onTo, spot, onRemoveSpot, errors }: {
  linear: boolean; from: number | ''; to: number | ''; onFrom: (v: number | '') => void; onTo: (v: number | '') => void;
  spot: { lat: number; lng: number } | null; onRemoveSpot: () => void; errors?: { from?: string; to?: string; spot?: string };
}) {
  const { t } = useTranslation();
  if (!linear && !spot) return null;
  const num = (v: string | number): number | '' => (v === '' ? '' : Number(v));
  const label = (
    <Group gap={4} wrap="nowrap" component="span">{t('map.chainageKm')}
      <Tooltip label={t('map.chainageTip')} multiline w={220} withArrow>
        <IconInfoCircle size={14} aria-label={t('map.chainageTip')} style={{ cursor: 'help' }} />
      </Tooltip>
    </Group>
  );
  return (
    <Stack gap="xs">
      {linear && (
        <Input.Wrapper label={label}>
          <SimpleGrid cols={2} mt={4}>
            <NumberInput label={t('map.chainageFrom')} min={0} max={99999.999} decimalScale={3} hideControls value={from} onChange={(v) => onFrom(num(v))} error={errors?.from} />
            <NumberInput label={t('map.chainageTo')} min={0} max={99999.999} decimalScale={3} hideControls value={to} onChange={(v) => onTo(num(v))} error={errors?.to} />
          </SimpleGrid>
        </Input.Wrapper>
      )}
      {spot && (
        <Group gap="xs">
          <Text fz="sm">{t('map.markedOnMap')}</Text>
          <Button size="compact-xs" variant="subtle" color="gray" onClick={onRemoveSpot}>{t('map.remove')}</Button>
          {errors?.spot && <Text fz="xs" c="red" role="alert">{errors.spot}</Text>}
        </Group>
      )}
    </Stack>
  );
}
