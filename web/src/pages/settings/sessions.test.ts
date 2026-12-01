import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { IDLE_MINUTES, MAX_HOURS, durationOf, endedFrom, endedMessage, endedText, idleLabel, maxLabel } from './sessions';

const lookup = (tree: unknown, key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
const plural = /_(zero|one|two|few|many|other)$/;

describe('session limits (0.30.0)', () => {
  it('offers exactly the values the server accepts', () => {
    expect([...IDLE_MINUTES]).toEqual([15, 30, 60, 120, 240, 480, 720]);
    expect([...MAX_HOURS]).toEqual([8, 12, 24, 72, 168, 720]);
  });

  it('counts a length in the largest whole unit', () => {
    expect(durationOf(15)).toEqual({ key: 'session.dur.minutes', count: 15 });
    expect(durationOf(60)).toEqual({ key: 'session.dur.hours', count: 1 });
    expect(durationOf(720)).toEqual({ key: 'session.dur.hours', count: 12 });
    expect(durationOf(1440)).toEqual({ key: 'session.dur.days', count: 1 });
    expect(maxLabel(72)).toEqual({ key: 'session.dur.days', count: 3 });
    expect(maxLabel(720)).toEqual({ key: 'session.dur.days', count: 30 });
    expect(maxLabel(12)).toEqual({ key: 'session.dur.hours', count: 12 });
    expect(idleLabel(null)).toBeNull();
    expect(maxLabel(null)).toBeNull();
  });

  it("has the idle message's key in both languages, with and without the length", () => {
    for (const m of [endedMessage('idle', 30), endedMessage('idle'), endedMessage('max', 480), endedMessage('max', null)]) {
      expect(m.key.startsWith('session.')).toBe(true);
      for (const tree of [en, ar]) expect(typeof lookup(tree, m.key)).toBe('string');
    }
    expect(endedMessage('idle', 30)).toEqual({ key: 'session.endedIdle', duration: { key: 'session.dur.minutes', count: 30 } });
    expect(endedMessage('idle').key).toBe('session.endedIdleAny');
  });

  it('has every length unit as a plural phrase in both languages', () => {
    for (const unit of ['minutes', 'hours', 'days']) {
      for (const tree of [en, ar]) {
        const group = lookup(tree, `session.dur`) as Record<string, string>;
        expect(Object.keys(group).filter((k) => k.replace(plural, '') === unit && plural.test(k)).length).toBeGreaterThanOrEqual(2);
      }
    }
  });

  it('writes the message with the length', () => {
    const t = (key: string, v?: Record<string, unknown>) => `${key}|${JSON.stringify(v ?? {})}`;
    expect(endedText(t, 'idle', 30)).toBe('session.endedIdle|{"duration":"session.dur.minutes|{\\"count\\":30}"}');
    expect(endedText(t, 'max', null)).toBe('session.endedMaxAny|{}');
  });

  it('reads the reason from a refused request', () => {
    const h = (o: Record<string, string>) => ({ get: (n: string) => o[n] ?? null });
    expect(endedFrom(401, h({ 'X-Session-Ended': 'idle', 'X-Session-Limit': '30' }))).toEqual({ kind: 'idle', minutes: 30 });
    expect(endedFrom(401, h({ 'X-Session-Ended': 'max' }))).toEqual({ kind: 'max', minutes: null });
    expect(endedFrom(401, h({ 'X-Session-Revoked': '1' }))).toBeNull();
    expect(endedFrom(403, h({ 'X-Session-Ended': 'idle' }))).toBeNull();
    expect(endedFrom(401, h({ 'X-Session-Ended': 'soon' }))).toBeNull();
  });

  it('"not set" says what really happens, and doesn\'t read like the "12 hours" choice (E3)', () => {
    for (const tree of [en, ar]) expect(String(lookup(tree, 'sessions.idleNone'))).toContain('30'); // the Android app (and a kept technician view) keep 30 days
    expect(String(lookup(en, 'sessions.idleNone'))).toContain('12 hours unused in a browser');
    expect(String(lookup(en, 'sessions.idleNone'))).toContain('Android app');
    expect(String(lookup(ar, 'sessions.idleNone'))).toContain('أندرويد');
    expect(String(lookup(en, 'sessions.idleNone'))).not.toMatch(/^Not set \(12 hours/);
  });

  it('has the settings and force-out phrases in both languages', () => {
    const keys = ['title', 'intro', 'idle', 'idleHint', 'idleNone', 'max', 'maxHint', 'maxNone', 'appNote', 'lastChanged'];
    const force = ['title', 'intro', 'reset', 'resetHint', 'resetSelf', 'newPassword', 'confirm', 'done', 'action'];
    for (const tree of [en, ar]) {
      for (const k of keys) expect(typeof lookup(tree, `sessions.${k}`)).toBe('string');
      for (const k of force) expect(typeof lookup(tree, `forceOut.${k}`)).toBe('string');
      expect(typeof lookup(tree, 'devices.signOutEverywhere')).toBe('string');
      expect(typeof lookup(tree, 'devices.everywhereSignedOut')).toBe('string');
    }
  });
});
