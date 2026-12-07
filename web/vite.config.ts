import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { fileURLToPath, URL } from 'node:url';
import { existsSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import type { Plugin } from 'vite';
import { precacheFiles } from './src/build/precache';
import { bundleGuard, MAP_WORKER_FILES } from './src/build/bundleGuard';
import { helpContent } from './src/build/helpContent';

// The release number lives in the repository's VERSION file (see docs/VERSIONING.md).
const versionFile = fileURLToPath(new URL('../VERSION', import.meta.url));
const appVersion = existsSync(versionFile) ? readFileSync(versionFile, 'utf8').trim() : '0.0.0-dev';
/** The one file that loads MapLibre at run time (src/map/maplibre.ts): it shares the library's chunk. */
const mapLibrary = fileURLToPath(new URL('./src/map/maplibre.ts', import.meta.url));

/** Every file of the build, for the technician view's service worker (public/tech-sw.js) to keep on the phone. */
function techPrecache(): Plugin {
  let outDir = 'dist';
  return {
    name: 'tech-precache',
    apply: 'build',
    configResolved(c) { outDir = resolve(c.root, c.build.outDir); },
    writeBundle() {
      const walk = (dir: string): string[] => readdirSync(dir).flatMap((f) => {
        const p = join(dir, f);
        return statSync(p).isDirectory() ? walk(p) : [relative(outDir, p).split('\\').join('/')];
      });
      const files = precacheFiles(walk(outDir));
      // Every build gets its own version, so phones replace their copy with the new release.
      const version = `${appVersion}-${Date.now().toString(36)}`;
      writeFileSync(join(outDir, 'tech-precache.json'), JSON.stringify({ version, files }));
    },
  };
}

export default defineConfig({
  // 0.43.0: helpContent() checks the help files and serves virtual:cmx-help/en, /ar and /meta (src/build/helpContent.ts).
  plugins: [react(), helpContent(), techPrecache(), bundleGuard()],
  define: { __APP_VERSION__: JSON.stringify(appVersion) },
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  server: {
    port: 5173,
    proxy: { '/api': { target: process.env.API_URL ?? 'http://127.0.0.1:5080', changeOrigin: false } },
  },
  build: {
    outDir: 'dist',
    chunkSizeWarningLimit: 1500,
    // 0.43.0: help pictures are never inlined, so each is a hashed file that stays in every cache while it is unchanged.
    assetsInlineLimit: (file) => (file.includes('/src/help/shots/') ? false : undefined),
    rollupOptions: {
      output: {
        // 0.42.0: hashes without dashes, so the phone's service worker can tell a file's older copies by the name before the last "-".
        hashCharacters: 'base36',
        // 0.43.0 (D12): help pictures go to assets/help/, which the phone's precache leaves out (src/build/precache.ts).
        assetFileNames: (info) => (info.originalFileNames?.some((f) => f.includes('src/help/shots/')) ? 'assets/help/[name]-[hash][extname]' : 'assets/[name]-[hash][extname]'),
        manualChunks: {
          mantine: ['@mantine/core', '@mantine/hooks', '@mantine/dates', '@mantine/form'],
          charts: ['recharts', '@mantine/charts'],
          // 0.42.0 (D19): MapLibre and its loader in one chunk named maplibre, loaded only when a map shows.
          maplibre: ['maplibre-gl', mapLibrary],
        },
      },
    },
  },
  // 0.42.0 (F1): the map's worker goes under tech/, inside the phone service worker's scope (/tech), so the phone can keep it.
  worker: {
    format: 'es',
    rollupOptions: { output: { entryFileNames: MAP_WORKER_FILES, chunkFileNames: MAP_WORKER_FILES, assetFileNames: 'tech/[name]-[hash][extname]', hashCharacters: 'base36' } },
  },
});
