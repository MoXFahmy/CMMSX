import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { FALLBACK_GLYPHS, precacheFiles } from './precache';

/**
 * What the phone keeps of each release (public/tech-sw.js). 0.42.0: the map's code, worker and other glyphs are left to the runtime map cache
 * (D20, C8); the fallback background's one glyph file comes with the release (final review M-m).
 */
describe('precache list', () => {
  it('keeps the old rules: no source maps, no list or service worker of its own, no dot files', () => {
    expect(precacheFiles(['index.html', 'assets/index-A1.js', 'assets/index-A1.js.map', 'tech-precache.json', 'tech-sw.js', '.vite/manifest.json', 'favicon.svg']))
      .toEqual(['index.html', 'assets/index-A1.js', 'favicon.svg']);
  });

  it('leaves out the map chunk, its styles, its worker and the rest of map-glyphs/', () => {
    expect(precacheFiles([
      'assets/maplibre-B1.js', 'assets/maplibre-B1.css', 'assets/maplibre-gl-csp-worker-C2.js', 'tech/maplibre-gl-worker-D4.js',
      'map-glyphs/OFL.txt', 'map-glyphs/Noto Sans Regular/256-511.pbf', 'assets/MapPage-D3.js',
    ])).toEqual(['assets/MapPage-D3.js']);
  });

  // Final review M-m: offline the map always uses the plain background, whose cluster counts need this one glyph file.
  it('keeps the fallback background\'s one glyph file with the release, so cluster counts draw offline', () => {
    expect(FALLBACK_GLYPHS).toBe('map-glyphs/Noto Sans Regular/0-255.pbf');
    expect(precacheFiles(['map-glyphs/Noto Sans Regular/0-255.pbf', 'map-glyphs/OFL.txt', 'index.html'])).toEqual(['map-glyphs/Noto Sans Regular/0-255.pbf', 'index.html']);
    const blank = readFileSync(fileURLToPath(new URL('../map/blankStyle.ts', import.meta.url)), 'utf8');
    expect(blank).toContain('/map-glyphs/{fontstack}/{range}.pbf');
    expect(blank).toContain('Noto Sans Regular');
    expect(existsSync(fileURLToPath(new URL('../../public/map-glyphs/Noto Sans Regular/0-255.pbf', import.meta.url)))).toBe(true);
  });

  it('keeps the map page itself and every other file in order', () => {
    expect(precacheFiles(['assets/MapPage-D3.js', 'assets/mantine-E5.js', 'index.html'])).toEqual(['assets/MapPage-D3.js', 'assets/mantine-E5.js', 'index.html']);
  });

  // 0.43.0 (D12, test 15): help pictures have their own cache on the phone; the help code and both language modules stay with the release.
  it('leaves out every help picture under assets/help/ and keeps the help JS chunks', () => {
    expect(precacheFiles([
      'assets/help/job-AbC1.webp', 'assets/help/x/y.webp', 'assets/HelpPages-D4.js', 'assets/en-E5.js', 'assets/ar-F6.js', 'index.html',
    ])).toEqual(['assets/HelpPages-D4.js', 'assets/en-E5.js', 'assets/ar-F6.js', 'index.html']);
  });
});
