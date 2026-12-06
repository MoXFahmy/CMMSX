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
});
