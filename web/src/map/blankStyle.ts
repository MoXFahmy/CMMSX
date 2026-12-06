import { DEFAULT_THEME } from '@mantine/core';
import type { StyleSpecification } from 'maplibre-gl';

/**
 * 0.42.0 (C24): the built-in background for when the map's tiles can't load: a plain light grey, no sources, and the one font the app ships
 * itself (public/map-glyphs, digits and Latin letters), so cluster counts still draw. Points, lines and the list keep working on it.
 */
export const MAP_FONT = ['Noto Sans Regular'];

/** A fresh style each time: MapLibre keeps and changes the object it is given. */
export function blankStyle(): StyleSpecification {
  return {
    version: 8,
    glyphs: '/map-glyphs/{fontstack}/{range}.pbf',
    sources: {},
    layers: [{ id: 'background', type: 'background', paint: { 'background-color': DEFAULT_THEME.colors.gray[1] } }],
  };
}
