import { isPosition } from './geo';

/**
 * 0.42.0 (§2, D21): a position from the device, with the rules of the Exact values: the browser's geolocation asked with high accuracy,
 * a 20 s timeout and a 30 s cache; the accuracy rounded up to whole metres (the server stores whole metres); under 50 m is fine, 50 to
 * 100 m is kept with a rough note, over 100 m is refused, and 1,000 m or more is Android's "approximate only" (its own text).
 */
export type Fix =
  | { ok: true; lat: number; lng: number; accuracyM: number; rough: boolean }
  | { ok: false; reason: 'denied' | 'unavailable' | 'timeout' | 'tooRough' | 'approximate' | 'oldApp'; accuracyM?: number };

export type AccuracyClass = 'ok' | 'rough' | 'tooRough' | 'approximate';

/** The class of an accuracy in metres. */
export function classifyAccuracy(m: number): AccuracyClass {
  if (m >= 1000) return 'approximate';
  if (m > 100) return 'tooRough';
  if (m >= 50) return 'rough';
  return 'ok';
}

/**
 * `refuseRough` (default true): the positions rule, which refuses a reading over 100 m and Android's approximate one. False keeps any
 * reading with its whole-metre accuracy (rough): for check-in, which judges "near" with the accuracy (D14, C13), and for measuring
 * distances (Nearest first, Walking order).
 */
export type FixOptions = { refuseRough?: boolean };

/** A browser reading as a fix: the accuracy rounded up to whole metres first, then classified. */
export function fixFromCoords(c: { latitude: number; longitude: number; accuracy: number }, o: FixOptions = {}): Fix {
  if (!isPosition(c.latitude, c.longitude) || !Number.isFinite(c.accuracy) || c.accuracy < 0) return { ok: false, reason: 'unavailable' };
  const accuracyM = Math.ceil(c.accuracy);
  const kind = classifyAccuracy(accuracyM);
  if (kind === 'tooRough' || kind === 'approximate') {
    if (o.refuseRough === false) return { ok: true, lat: c.latitude, lng: c.longitude, accuracyM, rough: true };
    return { ok: false, reason: kind, accuracyM };
  }
  return { ok: true, lat: c.latitude, lng: c.longitude, accuracyM, rough: kind === 'rough' };
}

const SHELL = /4CCMMS-Android\/(\d+)\.(\d+)\.(\d+)/;
const parts = (v: string) => v.split('.').map(Number);

/** True inside the Android app shell older than `version` (it cannot ask for a position); false in a browser and in a newer shell. */
export function oldShell(userAgent: string, version = '0.42.0'): boolean {
  const m = SHELL.exec(userAgent);
  if (!m) return false;
  const have = [Number(m[1]), Number(m[2]), Number(m[3])];
  const need = parts(version);
  for (let i = 0; i < 3; i++) if (have[i] !== need[i]) return have[i] < need[i];
  return false;
}

const OPTIONS: PositionOptions = { enableHighAccuracy: true, timeout: 20_000, maximumAge: 30_000 };
const REASONS = { 1: 'denied', 2: 'unavailable', 3: 'timeout' } as const;

/** One fix from the device, once, when asked: never watched, never kept. */
export function getFix(o: FixOptions = {}): Promise<Fix> {
  if (typeof navigator === 'undefined' || !navigator.geolocation) return Promise.resolve({ ok: false, reason: 'unavailable' });
  if (oldShell(navigator.userAgent)) return Promise.resolve({ ok: false, reason: 'oldApp' });
  return new Promise((resolve) => {
    navigator.geolocation.getCurrentPosition(
      (p) => resolve(fixFromCoords(p.coords, o)),
      (e) => resolve({ ok: false, reason: REASONS[e.code as 1 | 2 | 3] ?? 'unavailable' }),
      OPTIONS,
    );
  });
}
