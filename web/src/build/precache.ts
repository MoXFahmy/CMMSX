/**
 * What the phone keeps of each release (public/tech-sw.js installs every file listed in tech-precache.json): every file of the build but
 * source maps, the list and the service worker themselves, and dot files. 0.42.0 (D20, C8): also not the map's code, styles and worker
 * (names containing "maplibre") or the fallback glyphs (map-glyphs/), which only map users need: the service worker keeps those in its own
 * map cache the first time they load.
 */
const baseName = (f: string) => f.slice(f.lastIndexOf('/') + 1);

export function precacheFiles(files: string[]): string[] {
  return files.filter((f) => !f.endsWith('.map') && f !== 'tech-precache.json' && f !== 'tech-sw.js' && !f.startsWith('.')
    && !f.startsWith('map-glyphs/') && !baseName(f).includes('maplibre'));
}
