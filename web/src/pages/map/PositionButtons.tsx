import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import { Button, Group, Stack, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { LazyBoundary } from '@/components/LazyBoundary';
import type { PositionSource } from '@/api/types';
import type { LatLng } from '@/map/geo';
import { getFix } from '@/map/gps';
import { roundPosition } from '@/map/linePoints';
import { fixMessage } from '@/map/position';
import type { PickOnMapDialogProps } from './PickOnMapDialog';

/** The dialog is a lazy chunk: MapLibre stays out of the forms until someone picks (the bundle guard fails the build on a static import). */
const Dialog = lazy(() => import('./PickOnMapDialog'));

/** Opens the dialog (downloading it the first time); nothing while closed. */
export function PickDialog(props: PickOnMapDialogProps) {
  // Over a form someone is filling in: a file that can't load (a release replaced it) shows a small alert asking to save first, never a reload;
  // its Close shuts the dialog (onClose), so the form's Escape works again (final review F8).
  return props.opened
    ? <LazyBoundary message="map.notInTab" reload={false} onClose={props.onClose}><Suspense fallback={null}><Dialog {...props} /></Suspense></LazyBoundary>
    : null;
}

/** A position as a form takes it: how it was set, and a phone's accuracy in whole metres. */
export type PickedPosition = { lat: number; lng: number; source: PositionSource; accuracyM: number | null };

/**
 * 0.42.0 (§2): the buttons under a position's latitude and longitude. **Pick on map** (the dialog), **Use my position** (the device's
 * fix, once, shown with its accuracy, refused over 100 m) when `gps`, and **Clear** when `onClear` is given and there is a position.
 */
export function PositionButtons({ start, siteId, hasPosition, gps = false, onPicked, onClear, onPicking, pickHelp, mineHelp }: {
  start: LatLng | null; siteId?: string | null; hasPosition: boolean; gps?: boolean; onPicked: (p: PickedPosition) => void; onClear?: () => void;
  /** Told when the picker opens and closes, so a form modal under it can hold its own Escape (every open modal closes on one Escape). */
  onPicking?: (picking: boolean) => void;
  /** The help anchors of the two buttons, passed by each form as an object with one data-help key so the literal stays beside the form it belongs to (0.46.0). */
  pickHelp?: { 'data-help'?: string }; mineHelp?: { 'data-help'?: string };
}) {
  const { t } = useTranslation();
  const [picking, setPicking] = useState(false);
  const pick = (v: boolean) => { setPicking(v); onPicking?.(v); };
  // Gone while picking (the form modal closed): the form is told the picker is shut, so its Escape can never stay held (final review F8).
  const told = useRef(onPicking);
  useEffect(() => { told.current = onPicking; });
  useEffect(() => () => told.current?.(false), []);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  const useMyPosition = async () => {
    setBusy(true);
    setProblem(null);
    const fix = await getFix();
    setBusy(false);
    if (fix.ok) onPicked({ ...roundPosition({ lat: fix.lat, lng: fix.lng }), source: 'Gps', accuracyM: fix.accuracyM });
    else setProblem(fixMessage(fix, t));
  };

  return (
    <Stack gap={4}>
      <Group gap="xs">
        <Button {...pickHelp} size="xs" variant="default" onClick={() => { setProblem(null); pick(true); }}>{t('map.pickOnMap')}</Button>
        {gps && <Button {...mineHelp} size="xs" variant="default" loading={busy} onClick={useMyPosition}>{t('map.useMyPosition')}</Button>}
        {hasPosition && onClear && <Button size="xs" variant="subtle" color="gray" onClick={() => { setProblem(null); onClear(); }}>{t('common.clear')}</Button>}
      </Group>
      {problem && <Text fz="xs" c="red" role="alert">{problem}</Text>}
      <PickDialog opened={picking} onClose={() => pick(false)} start={start} siteId={siteId} mode="point"
        onPick={(r) => { if (!Array.isArray(r)) onPicked({ lat: r.lat, lng: r.lng, source: 'Map', accuracyM: null }); }} />
    </Stack>
  );
}
