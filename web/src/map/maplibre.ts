/**
 * 0.42.0: the only file that loads MapLibre at run time, with its styles and its worker. It is reached only through loadMapLibre
 * (./load.ts), so the library stays out of the first page and the map page's own chunk (the bundle guard checks the build).
 * MapLibre 6 is ES modules only and shapes Arabic labels itself: no CSP build and no RTL text plugin (that is WebAssembly, which the
 * CSP refuses). Its worker is a same-origin file that the build puts under /tech/, inside the phone service worker's scope (F1), so the
 * phone keeps it in the map cache like the rest of the map's code.
 */
import * as maplibregl from 'maplibre-gl';
import 'maplibre-gl/dist/maplibre-gl.css';
import workerUrl from 'maplibre-gl/dist/maplibre-gl-worker.mjs?worker&url';

maplibregl.setWorkerUrl(workerUrl);

export default maplibregl;
