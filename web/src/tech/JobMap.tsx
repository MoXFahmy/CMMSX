import { useState } from 'react';
import { Button, Card, Group, Stack, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useTranslation } from 'react-i18next';
import { IconMapPin, IconNavigation, IconRoute } from '@tabler/icons-react';
import { CodeText } from '@/components/CodeText';
import type { LatLng } from '@/map/geo';
import { getFix } from '@/map/gps';
import { timeIn } from '@/pages/work/CheckIns';
import { MapPanel } from './MapPanel';
import { checkInShown, distanceLabel, jobChainage, jobPoint, measureFix, openDirections, pressCheckIn, roundOrder, roundStops, type RoundStop } from './techMap';
import type { TechJob } from './types';
import { useTech } from './useTech';
import { useOrgZone } from './zone';

/** A walking order worked out on the phone: the stops, each step's metres and the total, from where the technician stood (never kept). */
type Walk = { fix: LatLng; order: RoundStop[]; hops: number[]; totalM: number };

/**
 * 0.42.0 (§6): what the map adds to a job on the phone, only with maps on and the map answer kept: the chainage ("At 7.250 km"),
 * **Directions**, **Check in** (when the organization has it on and I may), my latest check-in, and a round's **Walking order**. The
 * position asked for Check in is queued once (the server keeps only the distance); the one asked for the walking order stays here.
 */
export function JobMap({ job }: { job: TechJob }) {
  const { t } = useTranslation();
  const { mapsOn, map, queue, sent, add, online } = useTech();
  const zone = useOrgZone();
  const [busy, setBusy] = useState<'checkIn' | 'walk' | null>(null);
  const [walk, setWalk] = useState<Walk | null>(null);
  if (!mapsOn || !map) return null;

  const point = jobPoint(job.id, map);
  const chainage = jobChainage(job.id, map, t);
  const mayCheckIn = map.checkIn.on && map.can.checkIn && !!point;
  const checkedIn = checkInShown(job.id, map, [...sent, ...queue.filter((c) => c.state !== 'failed')]);
  const stops = job.roundAssets.length > 0 ? roundStops(job, map) : [];
  const anyStop = stops.some((s) => s.point !== null);
  if (!point && !chainage && !checkedIn && stops.length === 0) return null;

  // Both measure only (D14, C13): a rough or approximate fix is used with its accuracy; only refused permission, no signal or an old app say why.
  const deps = { getFix, userAgent: navigator.userAgent, t };
  const checkIn = async () => {
    setBusy('checkIn');
    try {
      const why = await pressCheckIn(job.id, { ...deps, add });
      if (why) notifications.show({ color: 'orange', message: why });
    } finally { setBusy(null); }
  };
  const walkingOrder = async () => {
    setBusy('walk');
    try {
      const m = await measureFix(deps);
      if ('why' in m) { notifications.show({ color: 'orange', message: m.why }); return; }
      setWalk({ fix: { lat: m.fix.lat, lng: m.fix.lng }, ...roundOrder(stops, m.fix) });
    } finally { setBusy(null); }
  };

  return (
    <>
      {(point || chainage || checkedIn) && (
        <Card withBorder p="sm">
          <Stack gap={6}>
            {chainage && <Text fz="sm">{chainage}</Text>}
            {(point || mayCheckIn) && (
              <Group gap="xs">
                {point && <Button size="sm" variant="light" leftSection={<IconNavigation size={16} />} onClick={() => openDirections(point.lat, point.lng)}>{t('techMap.directions')}</Button>}
                {mayCheckIn && <Button size="sm" variant="light" leftSection={<IconMapPin size={16} />} loading={busy === 'checkIn'} onClick={() => void checkIn()}>{t('techMap.checkIn')}</Button>}
              </Group>
            )}
            {mayCheckIn && <Text fz="xs" c="dimmed">{t('techMap.checkInPrivacy')}</Text>}
            {checkedIn && <Text fz="sm">{t('map.checkedIn', { time: timeIn(checkedIn.at, zone), n: checkedIn.distanceM })}</Text>}
          </Stack>
        </Card>
      )}
      {stops.length > 0 && (
        <Card withBorder p="sm">
          <Group justify="space-between" mb={6}>
            <Text fw={600}>{walk ? t('techMap.walkingOrder') : t('pm.assetsInRound')}</Text>
            {anyStop && <Button size="sm" variant="light" leftSection={<IconRoute size={16} />} loading={busy === 'walk'} onClick={() => void walkingOrder()}>{t('techMap.walkingOrder')}</Button>}
          </Group>
          <Stack gap={4}>
            {(walk?.order ?? stops).map((s, i) => (
              <Group key={s.id} justify="space-between" wrap="nowrap" gap="xs">
                <div style={{ minWidth: 0 }}>
                  <Text fz="sm" lineClamp={1}>{walk ? `${i + 1}. ` : ''}<CodeText>{s.assetNumber}</CodeText> · {s.name}</Text>
                  {walk && i < walk.hops.length && <Text fz="xs" c="dimmed">{distanceLabel(walk.hops[i], t)}</Text>}
                </div>
                {s.point && <Button size="compact-sm" variant="subtle" leftSection={<IconNavigation size={14} />} onClick={() => openDirections(s.point!.lat, s.point!.lng)}>{t('techMap.directions')}</Button>}
              </Group>
            ))}
          </Stack>
          {walk && (
            <Stack gap={6} mt="xs">
              <Text fz="sm" fw={600}>{t('techMap.total', { d: distanceLabel(walk.totalM, t) })}</Text>
              <MapPanel styleUrl={map.styleUrl} online={online} h={280} fix={walk.fix}
                walk={walk.order.filter((s) => s.point !== null).map((s, i) => ({ id: s.id, point: s.point!, n: i + 1 }))} />
            </Stack>
          )}
        </Card>
      )}
    </>
  );
}
