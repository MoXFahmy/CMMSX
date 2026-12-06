import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it, vi } from 'vitest';
import { syncMap, type MapSyncDeps } from './mapSync';
import type { TechMapData } from './types';

/**
 * 0.42.0 (§6): the phone's map after a refresh. It is asked for only while maps are on, with the stored copy's ETag; a 304 or a failure keeps
 * the stored copy (and a failure is told, so the map view can say it); maps off forgets the copy on the phone too.
 */
const stored = { styleUrl: 'stored' } as TechMapData;
const fresh = { styleUrl: 'fresh' } as TechMapData;

const deps = (over: Partial<MapSyncDeps> = {}) => ({
  loadMap: vi.fn(async () => ({ etag: '"m1"', data: stored })),
  saveMap: vi.fn(async () => {}),
  clearMap: vi.fn(async () => {}),
  fetchMap: vi.fn(async () => ({ data: fresh, etag: '"m2"' })),
  ...over,
});

describe('the phone\'s map after a refresh', () => {
  it('asks for it only while maps are on, with the stored copy\'s ETag, and keeps the new one', async () => {
    const d = deps();
    expect(await syncMap('u1', true, true, d)).toEqual({ map: fresh, failed: false });
    expect(d.fetchMap).toHaveBeenCalledWith('"m1"', true);
    expect(d.saveMap).toHaveBeenCalledWith('u1', fresh, '"m2"');
    expect(d.clearMap).not.toHaveBeenCalled();
  });

  it('keeps the stored copy when it has not changed (304)', async () => {
    const d = deps({ fetchMap: vi.fn(async () => null) });
    expect(await syncMap('u1', true, false, d)).toEqual({ map: stored, failed: false });
    expect(d.saveMap).not.toHaveBeenCalled();
  });

  it('keeps the stored copy when the map cannot be fetched, and says it failed', async () => {
    const d = deps({ fetchMap: vi.fn(async () => { throw new Error('Maps are off.'); }) });
    expect(await syncMap('u1', true, false, d)).toEqual({ map: stored, failed: true });
    const none = deps({ loadMap: vi.fn(async () => undefined), fetchMap: vi.fn(async () => { throw new Error('offline'); }) });
    expect(await syncMap('u1', true, false, none)).toEqual({ map: undefined, failed: true });
  });

  it('with maps off, asks for nothing and forgets the copy on the phone', async () => {
    const d = deps();
    expect(await syncMap('u1', false, false, d)).toEqual({ map: undefined, failed: false });
    expect(d.fetchMap).not.toHaveBeenCalled();
    expect(d.clearMap).toHaveBeenCalledWith('u1');
  });

  // Final review M-f: a refresh where /me didn't answer (or an older stored user read as off) must not delete a kept map.
  it('when maps are not known to be on or off, asks for nothing and keeps the copy on the phone', async () => {
    const d = deps();
    expect(await syncMap('u1', undefined, true, d)).toEqual({ map: undefined, failed: false });
    expect(d.fetchMap).not.toHaveBeenCalled();
    expect(d.clearMap).not.toHaveBeenCalled();
    expect(d.saveMap).not.toHaveBeenCalled();
  });

  it('the refresh clears the map only when /me answered maps off', () => {
    const src = readFileSync(fileURLToPath(new URL('./useTech.tsx', import.meta.url)), 'utf8');
    // The fallback when /me fails is "on" or "not known", never a plain false that would clear the stored map.
    expect(src).toContain('let on: boolean | undefined = mapsOnRef.current || undefined;');
    expect(src).not.toMatch(/let on = mapsOnRef\.current;/);
    expect(src).toMatch(/on = m\.mapsOn;/);
  });
});
