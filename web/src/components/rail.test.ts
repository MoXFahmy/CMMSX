import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { RAIL_WIDTH, railCollapsed, setRailCollapsed } from './rail';

/** A browser's storage, for tests that run without one. */
function memoryStorage(): Storage {
  const m = new Map<string, string>();
  return {
    get length() { return m.size; }, clear: () => m.clear(), key: (i) => [...m.keys()][i] ?? null,
    getItem: (k) => m.get(k) ?? null, setItem: (k, v) => { m.set(k, String(v)); }, removeItem: (k) => { m.delete(k); },
  };
}

beforeEach(() => vi.stubGlobal('localStorage', memoryStorage()));
afterEach(() => vi.unstubAllGlobals());

describe('rail', () => {
  it('is expanded by default', () => { expect(railCollapsed()).toBe(false); });
  it('remembers the collapsed state', () => {
    setRailCollapsed(true);
    expect(railCollapsed()).toBe(true);
    setRailCollapsed(false);
    expect(railCollapsed()).toBe(false);
  });
  it('survives storage that throws', () => {
    const broken = { getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); }, removeItem() { throw new Error('denied'); } };
    vi.stubGlobal('localStorage', broken);
    expect(railCollapsed()).toBe(false);
    expect(() => setRailCollapsed(true)).not.toThrow();
  });
  it('has the widths of the design', () => { expect(RAIL_WIDTH).toEqual({ full: 248, collapsed: 64 }); });
});
