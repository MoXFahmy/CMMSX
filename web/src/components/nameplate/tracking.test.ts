import { afterEach, describe, expect, it } from 'vitest';
import type { NameplateReadingView, NameplateStatus } from '@/api/types';
import { ApiError } from '@/api/client';
import { shouldTrack, subscribeTracked, trackedReadings, trackReading, untrackReading } from './tracking';

const reading = (status: NameplateStatus): NameplateReadingView => ({
  id: 'r1', assetId: 'a1', status, photoIds: [], proposal: null, failure: null, canDiscard: true,
  createdAt: '2026-12-03T10:00:00Z', requestedByName: 'Admin', clientId: null,
});

describe('the tracked readings', () => {
  afterEach(() => trackedReadings().forEach((r) => untrackReading(r.id)));

  it('adds a reading once: a repeat is refused', () => {
    expect(trackReading({ id: 'r1', assetId: 'a1', label: 'P-1' })).toBe(true);
    expect(trackReading({ id: 'r1', assetId: 'a1', label: 'P-1' })).toBe(false);
    expect(trackedReadings()).toEqual([{ id: 'r1', assetId: 'a1', label: 'P-1' }]);
  });

  it('removes a reading, and ignores one it does not have', () => {
    trackReading({ id: 'r1', assetId: 'a1', label: 'P-1' });
    trackReading({ id: 'r2', assetId: 'a2', label: 'P-2' });
    untrackReading('r1');
    untrackReading('nope');
    expect(trackedReadings().map((r) => r.id)).toEqual(['r2']);
  });

  it('tells its listeners about changes only', () => {
    let calls = 0;
    const stop = subscribeTracked(() => { calls += 1; });
    trackReading({ id: 'r1', assetId: 'a1', label: 'P-1' });
    trackReading({ id: 'r1', assetId: 'a1', label: 'P-1' });
    untrackReading('r1');
    untrackReading('r1');
    stop();
    trackReading({ id: 'r3', assetId: 'a3', label: 'P-3' });
    expect(calls).toBe(2);
  });
});

describe('shouldTrack (when the dialog goes away)', () => {
  it('tracks a reading still queued or being read', () => {
    expect(shouldTrack('r1', reading('Queued'))).toBe(true);
    expect(shouldTrack('r1', reading('Reading'))).toBe(true);
  });

  it('tracks a reading just created, before its first answer, and through a dropped connection', () => {
    expect(shouldTrack('r1', undefined)).toBe(true);
    expect(shouldTrack('r1', undefined, new ApiError(0, 'No connection'))).toBe(true);
    expect(shouldTrack('r1', reading('Reading'), new ApiError(0, 'No connection'))).toBe(true);
  });

  it('does not track a finished reading: the asset\'s banner shows it', () => {
    for (const status of ['Ready', 'Failed', 'Saved', 'Discarded'] as const) expect(shouldTrack('r1', reading(status))).toBe(false);
  });

  it('does not track when there is no reading yet, or it is gone or out of reach', () => {
    expect(shouldTrack(null, undefined)).toBe(false);
    expect(shouldTrack(undefined, undefined)).toBe(false);
    expect(shouldTrack('r1', undefined, new ApiError(404, 'Not found'))).toBe(false);
    expect(shouldTrack('r1', reading('Queued'), new ApiError(403, 'No'))).toBe(false);
  });
});
