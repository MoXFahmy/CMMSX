import { afterEach, describe, expect, it, vi } from 'vitest';
import { getFix } from './gps';

/** 0.42.0: getFix on the browser's geolocation, with the Exact values options and the reasons mapped (the pure parts are in position.test.ts). */
const stubGeolocation = (impl: (ok: PositionCallback, fail: PositionErrorCallback, options?: PositionOptions) => void, userAgent = 'Chrome') => {
  vi.stubGlobal('navigator', { userAgent, geolocation: { getCurrentPosition: impl } });
};

describe('getFix', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('asks with high accuracy, a 20 s timeout and a 30 s cache, and answers whole metres', async () => {
    let seen: PositionOptions | undefined;
    stubGeolocation((ok, _fail, options) => { seen = options; ok({ coords: { latitude: 30.1, longitude: 31.2, accuracy: 7.2 } } as GeolocationPosition); });
    expect(await getFix()).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 8, rough: false });
    expect(seen).toEqual({ enableHighAccuracy: true, timeout: 20_000, maximumAge: 30_000 });
  });

  it('maps the browser errors to a reason', async () => {
    for (const [code, reason] of [[1, 'denied'], [2, 'unavailable'], [3, 'timeout']] as const) {
      stubGeolocation((_ok, fail) => fail({ code } as GeolocationPositionError));
      expect(await getFix()).toEqual({ ok: false, reason });
    }
  });

  it('keeps a rough or approximate reading when asked not to refuse it (check-in and distances, D14), with its whole-metre accuracy', async () => {
    stubGeolocation((ok) => ok({ coords: { latitude: 30.1, longitude: 31.2, accuracy: 150.4 } } as GeolocationPosition));
    expect(await getFix()).toEqual({ ok: false, reason: 'tooRough', accuracyM: 151 });
    expect(await getFix({ refuseRough: false })).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 151, rough: true });
    stubGeolocation((ok) => ok({ coords: { latitude: 30.1, longitude: 31.2, accuracy: 2000 } } as GeolocationPosition));
    expect(await getFix({ refuseRough: false })).toEqual({ ok: true, lat: 30.1, lng: 31.2, accuracyM: 2000, rough: true });
  });

  it('is unavailable without geolocation, and says "update the app" in an app shell older than 0.42.0', async () => {
    vi.stubGlobal('navigator', { userAgent: 'Chrome' });
    expect(await getFix()).toEqual({ ok: false, reason: 'unavailable' });
    stubGeolocation(() => { throw new Error('not asked'); }, 'Mozilla/5.0 4CCMMS-Android/0.41.0');
    expect(await getFix()).toEqual({ ok: false, reason: 'oldApp' });
  });
});
