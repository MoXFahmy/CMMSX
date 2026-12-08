/**
 * Records the map files the help pictures need (0.43.0, spec §10 "Determinism" 4, plan D14): the style, its TileJSON, sprites, glyph
 * ranges and the vector tiles around the CAI, ALX and DXB demo sites, into tiles/<host>/<path> (lib.tilePath), where capture.mjs answers
 * the map host from. The style and TileJSON are kept as they are, attribution included, and tiles/attribution.txt lists it.
 *
 * Run by the release controller, with a network, outside the capture stack (Node 22, no npm):
 *   docker run --rm -v "$WT/scripts/help-shots":/w -w /w node:22 node record-tiles.mjs
 * Files already recorded are kept, so a second run only adds what is missing. The output (about 70 MB) is kept locally and git-ignored,
 * not committed: run it once on each new machine before scripts/help-shots.sh, which stops without the recorded style.
 */
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import * as lib from './lib.mjs';

const OUT = join(dirname(fileURLToPath(import.meta.url)), 'tiles');
/** The style of compose.yml's Maps__StyleUrl. */
const STYLE_URL = lib.MAP_STYLE_URL;
/** The glyph ranges of Latin, Arabic and the punctuation the demo data's labels use. */
const GLYPH_RANGES = ['0-255', '256-511', '512-767', '768-1023', '1536-1791', '1792-2047', '7680-7935', '8192-8447', '64256-64511', '64512-64767', '64768-65023', '65024-65279'];
const SCREENS = { desktop: { w: 1280, h: 800 }, phone: { w: 360, h: 780 } };
/** The demo sites (SampleData.cs:19–21) and the sample water main (SampleMaps), lon/lat. */
const SITES = { CAI: [31.2357, 30.0444], ALX: [29.9187, 31.2001], DXB: [55.2708, 25.2048] };
const WATER_MAIN = { west: 31.2357, south: 30.0444, east: 31.31, north: 30.054 };
const ALL_SITES = { west: 29.9187, south: 25.2048, east: 55.2708, north: 31.2001 };
/** fitBounds padding of the map screens (MapPage, PickOnMapDialog). */
const PADDING = 48;
/**
 * The phone's map on My jobs (picture fix 1, M1): 420 px high (TechApp MyJobsPage) and the phone's width less the page's padding, fitted
 * with 40 px (TechMap) to the jobs under Today: Ahmed Hassan's jobs at the ALX and CAI sites, or one job alone at zoom 16 (the tech-map
 * guide searches for its job, whose asset fixtures.json places at MAP_JOB).
 */
const TECH_MAP = { w: 336, h: 420 };
const TECH_PADDING = 40;
const MAP_JOB = [29.9105, 31.2032];
const TECH_TODAY = { west: 29.9105, south: 30.0444, east: 31.2357, north: 31.2032 };

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
let fetched = 0;
let kept = 0;
const failed = [];

/** Fetches a URL into tiles/ unless it is there; returns the body (read back when kept) or null. */
async function record(url, { need = true } = {}) {
  const rel = lib.tilePath(url);
  if (!rel) throw new Error(`Not a map address: ${url}`);
  const file = join(OUT, rel);
  if (existsSync(file)) {
    kept += 1;
    return readFileSync(file);
  }
  for (let attempt = 1; attempt <= 3; attempt++) {
    try {
      const res = await fetch(url, { headers: { 'User-Agent': 'CMX help capture map recorder' }, signal: AbortSignal.timeout(30_000) });
      if (res.status === 204 || res.status === 404) {
        if (need) failed.push(`${res.status} ${url}`);
        return null;
      }
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const body = Buffer.from(await res.arrayBuffer());
      mkdirSync(dirname(file), { recursive: true });
      writeFileSync(file, body);
      fetched += 1;
      return body;
    } catch (e) {
      if (attempt === 3) {
        failed.push(`${e.message} ${url}`);
        return null;
      }
      await sleep(1000 * attempt);
    }
  }
  return null;
}

const json = async (url) => {
  const body = await record(url);
  if (!body) throw new Error(`Could not record ${url}.`);
  return JSON.parse(body.toString('utf8'));
};

/** Latitude of a fractional tile row at zoom 0 (inverse Web Mercator). */
const rowToLat = (y) => (Math.atan(Math.sinh(Math.PI * (1 - 2 * y))) * 180) / Math.PI;

/** The centre of a box as fitBounds puts it: halfway in Web Mercator, [lon, lat]. */
function boxCentre(box) {
  const [x0, y0] = lib.lonLatToTile(box.west, box.north, 0);
  const [x1, y1] = lib.lonLatToTile(box.east, box.south, 0);
  return [(x0 + x1) / 2 * 360 - 180, rowToLat((y0 + y1) / 2)];
}

/** The views the map guides show: [lon, lat, zoom, screen]. */
function views() {
  const out = [];
  for (const screen of Object.values(SCREENS)) {
    out.push([31.2357, 30.0444, 5, screen]); // MapView's first view (MapView.tsx:46)
    for (const box of [ALL_SITES, WATER_MAIN]) {
      out.push([...boxCentre(box), lib.fitZoom(box, screen.w, screen.h, PADDING), screen]);
    }
    for (const [lon, lat] of Object.values(SITES)) for (let z = 12; z <= 16; z++) out.push([lon, lat, z, screen]);
  }
  out.push([...boxCentre(TECH_TODAY), lib.fitZoom(TECH_TODAY, TECH_MAP.w, TECH_MAP.h, TECH_PADDING), TECH_MAP]);
  for (let z = 14; z <= 16; z++) out.push([...MAP_JOB, z, TECH_MAP]);
  return out;
}

/** Tile addresses of one vector source for every view: the zoom MapLibre draws (floor, within the source's zooms) and the one above it. */
function tileUrls(tilejson) {
  const urls = new Set();
  const min = tilejson.minzoom ?? 0;
  const max = tilejson.maxzoom ?? 14;
  for (const [lon, lat, zoom, { w, h }] of views()) {
    const z = Math.min(max, Math.max(min, Math.floor(zoom)));
    for (const tz of new Set([z, Math.max(min, z - 1)])) {
      const r = lib.tileRange({ lon, lat, zoom, w, h }, tz, 1);
      for (let x = r.x0; x <= r.x1; x++) {
        for (let y = r.y0; y <= r.y1; y++) {
          for (const t of tilejson.tiles) urls.add(t.replace('{z}', tz).replace('{x}', x).replace('{y}', y));
        }
      }
    }
  }
  return [...urls].sort();
}

/** The font stacks the style's layers name (literal text-font lists). */
function fontStacks(style) {
  const stacks = new Set();
  for (const layer of style.layers ?? []) {
    const f = layer.layout?.['text-font'];
    if (Array.isArray(f) && f.length > 0 && f.every((x) => typeof x === 'string')) stacks.add(f.join(','));
  }
  return [...stacks].sort();
}

async function inBatches(urls, size, fn) {
  for (let i = 0; i < urls.length; i += size) await Promise.all(urls.slice(i, i + size).map(fn));
}

async function main() {
  const style = await json(STYLE_URL);
  const attribution = new Set();
  const tiles = [];
  for (const source of Object.values(style.sources ?? {})) {
    if (source.attribution) attribution.add(source.attribution);
    if (source.type !== 'vector' && source.type !== 'raster') continue;
    const tilejson = source.url ? await json(source.url) : source;
    if (tilejson.attribution) attribution.add(tilejson.attribution);
    if (Array.isArray(tilejson.tiles)) tiles.push(...tileUrls(tilejson));
  }
  const sprites = typeof style.sprite === 'string' ? [style.sprite] : (style.sprite ?? []).map((s) => s.url);
  for (const base of sprites) for (const suffix of ['.json', '.png', '@2x.json', '@2x.png']) await record(`${base}${suffix}`);
  const glyphs = [];
  if (style.glyphs) {
    for (const stack of fontStacks(style)) {
      for (const range of GLYPH_RANGES) glyphs.push(style.glyphs.replace('{fontstack}', stack).replace('{range}', range));
    }
  }
  await inBatches(glyphs, 6, (u) => record(u, { need: false }));
  await inBatches(tiles, 6, (u) => record(u));
  writeFileSync(join(OUT, 'attribution.txt'), `${[...attribution].join('\n')}\n`);
  console.log(`Map files: ${fetched} recorded, ${kept} already there (${tiles.length} tiles, ${glyphs.length} glyph ranges, ${sprites.length} sprite sets).`);
  if (failed.length > 0) {
    console.log(`Not recorded (${failed.length}):\n${failed.join('\n')}`);
    process.exit(1);
  }
}

main().catch((e) => {
  console.error(e.message);
  process.exit(1);
});
