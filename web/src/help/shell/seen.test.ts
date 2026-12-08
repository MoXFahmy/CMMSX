import { describe, expect, it } from 'vitest';
import { isUnseen, markRead, markSeen, newer, READ_KEY, readIds, SEEN_KEY } from './seen';

/** A Map-backed fake of localStorage's two calls. */
const store = () => {
  const m = new Map<string, string>();
  return { getItem: (k: string) => m.get(k) ?? null, setItem: (k: string, v: string) => { m.set(k, v); }, m };
};
/** A storage that throws on every call, as Safari's private mode can. */
const broken = { getItem: (): string | null => { throw new Error('denied'); }, setItem: () => { throw new Error('denied'); } };

describe('the What\'s new dot and the read ticks (cmx.help.seen, cmx.help.read)', () => {
  it('compares versions as numbers (D29)', () => {
    expect(newer('0.100.0', '0.43.0')).toBe(true);
    expect(newer('0.43.0', '0.43.0')).toBe(false);
  });

  it('shows the dot until the newest version is seen, and again for a newer one', () => {
    const s = store();
    expect(isUnseen('0.43.0', s)).toBe(true);
    markSeen('0.43.0', s);
    expect(s.m.get(SEEN_KEY)).toBe('0.43.0');
    expect(isUnseen('0.43.0', s)).toBe(false);
    expect(isUnseen('0.43.1', s)).toBe(true);
    expect(isUnseen('', s)).toBe(false);
    expect(isUnseen('', store())).toBe(false);
  });

  it('never moves the seen version back (another tab saw a newer one)', () => {
    const s = store();
    markSeen('0.44.0', s);
    markSeen('0.43.0', s);
    expect(s.m.get(SEEN_KEY)).toBe('0.44.0');
  });

  it('keeps the newest 500 read guides, newest last, each once', () => {
    const s = store();
    for (let i = 0; i < 502; i++) markRead(`guide-${i}`, s);
    const ids = readIds(s);
    expect(ids).toHaveLength(500);
    expect(ids[0]).toBe('guide-2');
    expect(ids.at(-1)).toBe('guide-501');
    markRead('guide-10', s);
    expect(readIds(s).filter((x) => x === 'guide-10')).toHaveLength(1);
    expect(readIds(s).at(-1)).toBe('guide-10');
    expect(readIds(s)).toHaveLength(500);
  });

  it('reads nothing from a missing or broken value', () => {
    const s = store();
    expect(readIds(s)).toEqual([]);
    s.setItem(READ_KEY, '{not json');
    expect(readIds(s)).toEqual([]);
    s.setItem(READ_KEY, '["a", 3, "b"]');
    expect(readIds(s)).toEqual(['a', 'b']);
  });

  it('survives a storage that throws: no dot, no ticks, no error', () => {
    expect(isUnseen('0.43.0', broken)).toBe(false);
    expect(readIds(broken)).toEqual([]);
    expect(() => markSeen('0.43.0', broken)).not.toThrow();
    expect(() => markRead('a-b', broken)).not.toThrow();
  });
});
