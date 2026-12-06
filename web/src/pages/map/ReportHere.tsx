import { useState } from 'react';
import { Button, CloseButton, Group, Loader, Paper, Radio, Stack, Text } from '@mantine/core';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { P, useAuth } from '@/auth/AuthContext';
import { useHierarchy } from '@/components/LocationPicker';
import { roundDistance, type LatLng } from '@/map/geo';
import { useNear, type NearAnswer } from './mapData';
import { reportLink } from './reportLink';

/**
 * 0.42.0 (§5): "Report a problem here": what is near the tapped spot (the assets nearest first, then the nearest location and the site), then
 * a request or a work order prefilled with the one picked and the spot itself.
 */
export type ReportChoice = { siteId: string | null; locationId: string | null; assetId: string | null };

type Option = { value: string; label: string; distanceM: number | null };

/** The suggestions in the sheet's order, as radio values `asset:id`, `location:id`, `site:id`. */
export function nearOptions(near: NearAnswer | undefined): Option[] {
  if (!near) return [];
  return [
    ...near.assets.map((a) => ({ value: `asset:${a.id}`, label: `${a.number} · ${a.name}`, distanceM: a.distanceM })),
    ...(near.location ? [{ value: `location:${near.location.id}`, label: near.location.name, distanceM: near.location.distanceM }] : []),
    ...(near.site ? [{ value: `site:${near.site.id}`, label: near.site.name, distanceM: null }] : []),
  ];
}

/** Under 1 km in metres rounded to 10, else km with one decimal: the map's one rounding (`roundDistance`, as the phone's Nearest; final review M-k). */
export function distanceText(m: number, t: TFunction): string {
  const d = roundDistance(m);
  return d.unit === 'm' ? t('map.metres', { n: d.value }) : t('map.km', { n: d.value });
}

export function ReportHere({ point, onRequest, onClose }: { point: LatLng; onRequest: (choice: ReportChoice) => void; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const { data, isLoading, isError } = useNear(point);
  const { data: hierarchy } = useHierarchy();
  const options = nearOptions(data);
  const [picked, setPicked] = useState<string | null>(null);
  const value = picked && options.some((o) => o.value === picked) ? picked : options[0]?.value ?? null;

  const choice = (): ReportChoice => {
    const site = data?.site?.id ?? null;
    const [kind, id] = value ? value.split(':') : [null, null];
    if (kind === 'asset') return { siteId: site, locationId: null, assetId: id };
    // The location's own site: the nearest site may be another one.
    if (kind === 'location') return { siteId: hierarchy?.locations.find((l) => l.id === id)?.siteId ?? site, locationId: id, assetId: null };
    return { siteId: kind === 'site' ? id : site, locationId: null, assetId: null };
  };

  return (
    <Paper withBorder shadow="md" p="sm" role="dialog" aria-label={t('map.report')}>
      <Stack gap="xs">
        <Group justify="space-between" wrap="nowrap">
          <Text fw={600} fz="sm">{t('map.report')}</Text>
          <CloseButton size="sm" onClick={onClose} aria-label={t('common.close')} />
        </Group>
        {/* A failed lookup is not "nothing near" (final review M-k): say it failed; the buttons still open the form without a suggestion. */}
        {isLoading ? <Loader size="sm" /> : isError ? <Text fz="sm" c="red" role="alert">{t('map.nearFailed')}</Text>
          : options.length === 0 ? <Text fz="sm" c="dimmed">{t('map.nothingNear')}</Text> : (
          <>
            <Text fz="sm" c="dimmed">{t('map.pickNear')}</Text>
            <Radio.Group value={value} onChange={setPicked}>
              <Stack gap={6}>
                {options.map((o) => (
                  <Radio key={o.value} value={o.value} size="xs"
                    label={<Text fz="sm" component="span">{o.label}{o.distanceM != null && <Text component="span" fz="xs" c="dimmed">{` · ${distanceText(o.distanceM, t)}`}</Text>}</Text>} />
                ))}
              </Stack>
            </Radio.Group>
          </>
        )}
        <Group justify="flex-end" gap="xs">
          {can(P.requestsCreate) && <Button size="xs" variant="default" disabled={isLoading} onClick={() => onRequest(choice())}>{t('map.newRequest')}</Button>}
          {can(P.woCreate) && (
            <Button size="xs" disabled={isLoading} onClick={() => navigate(reportLink('workOrder', { ...choice(), lat: point.lat, lng: point.lng }))}>{t('wo.new')}</Button>
          )}
        </Group>
      </Stack>
    </Paper>
  );
}
