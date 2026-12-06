import { lazy, Suspense } from 'react';
import { Center, Loader } from '@mantine/core';
import { LazyBoundary } from '@/components/LazyBoundary';
import type { TechMapProps } from './TechMap';

/**
 * 0.42.0 (§6): the phone's map, loaded only when shown (its file is kept with the release; MapLibre's files are kept the first time the
 * map opens). Never reloads the page by itself (reload={false}): the job page under it may hold a comment being typed.
 */
const TechMap = lazy(() => import('./TechMap'));

export function MapLoading({ h = 320 }: { h?: number | string }) {
  return <Center h={h}><Loader size="sm" /></Center>;
}

export function MapPanel(props: TechMapProps) {
  return <LazyBoundary message="map.loadFailed" reload={false}><Suspense fallback={<MapLoading />}><TechMap {...props} /></Suspense></LazyBoundary>;
}
