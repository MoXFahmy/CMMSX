/**
 * What the phone keeps of each release (public/tech-sw.js installs every file listed in tech-precache.json): every file of the build but
 * source maps, the list and the service worker themselves, and dot files. 0.42.0 (D20, C8): also not the map's code, styles and worker
 * (names containing "maplibre") or the rest of map-glyphs/, which only map users need: the service worker keeps those in its own map cache
 * the first time they load. The one fallback glyph file is kept with the release (76 kB, final review M-m): offline the map always falls back
 * to the plain background, and its cluster counts need that file even on a phone that never needed the fallback while online.
 * 0.43.0 (D12): also not the help pictures (assets/help/), which have their own cache on the phone; the help code and both language
 * modules are ordinary JS chunks and stay, so guide text is always on the phone.
 */
const baseName = (f: string) => f.slice(f.lastIndexOf('/') + 1);

/** The fallback background's only glyph range (blankStyle.ts: Noto Sans Regular 0–255, for the cluster counts). */
export const FALLBACK_GLYPHS = 'map-glyphs/Noto Sans Regular/0-255.pbf';

export function precacheFiles(files: string[]): string[] {
  return files.filter((f) => !f.endsWith('.map') && f !== 'tech-precache.json' && f !== 'tech-sw.js' && !f.startsWith('.')
    && (f === FALLBACK_GLYPHS || !f.startsWith('map-glyphs/')) && !baseName(f).includes('maplibre') && !f.startsWith('assets/help/'));
}
