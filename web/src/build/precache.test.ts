import { describe, expect, it } from 'vitest';
import { precacheFiles } from './precache';

/** What the phone keeps of each release (public/tech-sw.js). 0.42.0: the map's code, worker and glyphs are left to the runtime map cache (D20, C8). */
describe('precache list', () => {
  it('keeps the old rules: no source maps, no list or service worker of its own, no dot files', () => {
    expect(precacheFiles(['index.html', 'assets/index-A1.js', 'assets/index-A1.js.map', 'tech-precache.json', 'tech-sw.js', '.vite/manifest.json', 'favicon.svg']))
      .toEqual(['index.html', 'assets/index-A1.js', 'favicon.svg']);
  });

  it('leaves out the map chunk, its styles, its worker and the fallback glyphs', () => {
    expect(precacheFiles([
      'assets/maplibre-B1.js', 'assets/maplibre-B1.css', 'assets/maplibre-gl-csp-worker-C2.js', 'tech/maplibre-gl-worker-D4.js',
      'map-glyphs/Noto Sans Regular/0-255.pbf', 'map-glyphs/OFL.txt', 'assets/MapPage-D3.js',
    ])).toEqual(['assets/MapPage-D3.js']);
  });

  it('keeps the map page itself and every other file in order', () => {
    expect(precacheFiles(['assets/MapPage-D3.js', 'assets/mantine-E5.js', 'index.html'])).toEqual(['assets/MapPage-D3.js', 'assets/mantine-E5.js', 'index.html']);
  });
});
