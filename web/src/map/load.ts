/** 0.42.0: MapLibre on demand: the map's chunk downloads the first time a map is shown, never with the first page. */
export const loadMapLibre = () => import('./maplibre').then((m) => m.default);

export type MapLibre = Awaited<ReturnType<typeof loadMapLibre>>;
