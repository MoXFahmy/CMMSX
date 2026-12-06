import { describe, expect, it, vi } from 'vitest';
import { renderHtml } from '@/test/render';
import '@/i18n';
import i18n from '@/i18n';
import { LazyBoundary, LazyFailed } from './LazyBoundary';
import { RELOAD_KEY, RELOAD_WINDOW_MS, reloadOnceOnStaleChunk, shouldReload } from './staleChunk';

/**
 * 0.42.0 (review fix): a lazy page whose file can't load (a release replaced it while the tab was open, or no connection) shows a
 * message with Refresh instead of a blank app, and the page reloads by itself once, never in a loop.
 */
describe('reload guard', () => {
  it('reloads the first time, and again only after 30 s', () => {
    expect(RELOAD_WINDOW_MS).toBe(30_000);
    expect(shouldReload(null, 1_000_000, true)).toBe(true);
    expect(shouldReload('1000000', 1_000_000 + 29_999, true)).toBe(false);
    expect(shouldReload('1000000', 1_000_000 + 30_000, true)).toBe(true);
    expect(shouldReload('not a time', 1_000_000, true)).toBe(true);
  });

  it('never reloads offline: the browser would only show its own error page', () => {
    expect(shouldReload(null, 1_000_000, false)).toBe(false);
  });
});

describe('reload once on a stale file', () => {
  const storage = (start: Record<string, string> = {}) => {
    const values = { ...start };
    return { values, getItem: (k: string) => values[k] ?? null, setItem: (k: string, v: string) => { values[k] = v; } };
  };
  const event = () => ({ preventDefault: vi.fn() });

  it('reloads, notes the time and stops Vite throwing', () => {
    const s = storage();
    const e = event();
    const reload = vi.fn();
    expect(reloadOnceOnStaleChunk(e, s, 5_000_000, true, reload)).toBe(true);
    expect(reload).toHaveBeenCalledOnce();
    expect(e.preventDefault).toHaveBeenCalledOnce();
    expect(s.values[RELOAD_KEY]).toBe('5000000');
  });

  it('lets the error through to the message when it reloaded a moment ago', () => {
    const s = storage({ [RELOAD_KEY]: '5000000' });
    const e = event();
    const reload = vi.fn();
    expect(reloadOnceOnStaleChunk(e, s, 5_010_000, true, reload)).toBe(false);
    expect(reload).not.toHaveBeenCalled();
    expect(e.preventDefault).not.toHaveBeenCalled();
  });

  it('lets the error through offline or when the browser keeps no session storage', () => {
    const reload = vi.fn();
    expect(reloadOnceOnStaleChunk(event(), storage(), 5_000_000, false, reload)).toBe(false);
    const broken = { getItem: () => { throw new Error('blocked'); }, setItem: () => { throw new Error('blocked'); } };
    expect(reloadOnceOnStaleChunk(event(), broken, 5_000_000, true, reload)).toBe(false);
    expect(reload).not.toHaveBeenCalled();
  });
});

describe('lazy boundary', () => {
  it('turns a failed load into its message', () => {
    expect(LazyBoundary.getDerivedStateFromError(new Error('Failed to fetch dynamically imported module'))).toEqual({ failed: true });
  });

  it('shows the message with Refresh', async () => {
    const html = renderHtml(<LazyFailed message="map.loadFailed" />);
    expect(html).toContain('The map couldn&#x27;t load. Check your connection, then reload the page.');
    expect(html).toContain('Refresh');
    await i18n.changeLanguage('ar');
    try {
      const ar = renderHtml(<LazyFailed message="map.loadFailed" />);
      expect(ar).toContain('تعذّر تحميل الخريطة. تحقّق من اتصالك ثم أعد تحميل الصفحة.');
      expect(ar).toContain('تحديث');
    } finally { await i18n.changeLanguage('en'); }
  });
});

describe('a boundary that keeps an open form', () => {
  it('listens for a stale file (and reloads once) by default, never with reload={false}', () => {
    const add = vi.fn();
    vi.stubGlobal('window', { addEventListener: add, removeEventListener: vi.fn() });
    try {
      new LazyBoundary({ message: 'map.loadFailed', children: null }).componentDidMount();
      expect(add).toHaveBeenCalledWith('vite:preloadError', expect.any(Function));
      add.mockClear();
      new LazyBoundary({ message: 'map.loadFailed', children: null, reload: false }).componentDidMount();
      expect(add).not.toHaveBeenCalled();
    } finally { vi.unstubAllGlobals(); }
  });
});
