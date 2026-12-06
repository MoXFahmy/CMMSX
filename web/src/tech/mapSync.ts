import type { TechMapData } from './types';

/** What the map refresh needs: the stored copy (store.ts) and the server (api.ts), passed in so it can be tested without either. */
export type MapSyncDeps = {
  loadMap(userId: string): Promise<{ etag?: string; data: TechMapData } | undefined>;
  saveMap(userId: string, data: TechMapData, etag?: string): Promise<void>;
  clearMap(userId: string): Promise<void>;
  fetchMap(etag?: string, background?: boolean): Promise<{ data: TechMapData; etag?: string } | null>;
};

/**
 * The phone's map after a refresh (0.42.0). Asked for only while maps are on, with the stored copy's ETag; a 304 keeps the stored copy,
 * and so does a failure (best effort: it never fails the refresh), which is told so the map view can say the map couldn't load. With maps
 * off (`false`: /me answered so) nothing is asked and the copy on the phone is forgotten. `undefined` is "not known": /me didn't answer and
 * the phone doesn't know maps are on (an older app's stored user, or a phone that last heard off), so nothing is asked and nothing is
 * forgotten (final review M-f): only /me saying off clears a kept map.
 */
export async function syncMap(userId: string, on: boolean | undefined, background: boolean, deps: MapSyncDeps): Promise<{ map: TechMapData | undefined; failed: boolean }> {
  if (on === undefined) return { map: undefined, failed: false };
  if (!on) {
    await deps.clearMap(userId);
    return { map: undefined, failed: false };
  }
  const saved = await deps.loadMap(userId);
  try {
    const fresh = await deps.fetchMap(saved?.etag, background);
    if (!fresh) return { map: saved?.data, failed: false };
    await deps.saveMap(userId, fresh.data, fresh.etag);
    return { map: fresh.data, failed: false };
  } catch {
    return { map: saved?.data, failed: true };
  }
}
