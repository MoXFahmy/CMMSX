import { describe, expect, it } from 'vitest';
import { blankStyle, MAP_FONT } from './blankStyle';

/** 0.42.0 (C24): the built-in background when tiles fail: a plain background, no sources, our own digit glyphs. */
describe('blank style', () => {
  it('is a version 8 style with only a background and the local glyphs', () => {
    const s = blankStyle();
    expect(s.version).toBe(8);
    expect(s.glyphs).toBe('/map-glyphs/{fontstack}/{range}.pbf');
    expect(Object.keys(s.sources)).toEqual([]);
    expect(s.layers.map((l) => l.type)).toEqual(['background']);
  });
  it('names the one font the fallback ships (cluster counts draw in it on every background)', () => {
    expect(MAP_FONT).toEqual(['Noto Sans Regular']);
  });
  it('is a fresh object each time (MapLibre keeps the style it is given)', () => {
    expect(blankStyle()).not.toBe(blankStyle());
  });
});
