import { readFileSync } from 'node:fs';
import type React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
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
    expect(html).toContain('The map couldn&#x27;t load. Check your connection.');
    expect(html).toContain('Refresh');
    await i18n.changeLanguage('ar');
    try {
      const ar = renderHtml(<LazyFailed message="map.loadFailed" />);
      expect(ar).toContain('تعذّر تحميل الخريطة. تحقّق من اتصالك.');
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

// Final review F8: Pick on map after a release (its file is gone) over a form someone is filling in.
describe('a failed piece over a form', () => {
  const failed = (props: { message: string; reload?: boolean; onClose?: () => void }) => {
    const b = new LazyBoundary({ children: null, ...props });
    b.state = LazyBoundary.getDerivedStateFromError(new Error('Failed to fetch dynamically imported module'));
    b.setState = vi.fn() as typeof b.setState;
    return b;
  };

  it('shows a small alert asking to save first, with Close and no Refresh', async () => {
    const html = withoutStyles(renderHtml(<>{failed({ message: 'map.notInTab', reload: false, onClose: vi.fn() }).render()}</>));
    expect(html).toContain('The map isn&#x27;t available in this tab. Save your changes, then reload the page.');
    expect(html).toContain('>Close<');
    expect(html).not.toContain('Refresh');
    expect(html).toContain('role="alert"');
    await i18n.changeLanguage('ar');
    try {
      const ar = renderHtml(<>{failed({ message: 'map.notInTab', reload: false, onClose: vi.fn() }).render()}</>);
      expect(ar).toContain('الخريطة غير متاحة في هذا التبويب. احفظ تغييراتك ثم أعد تحميل الصفحة.');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('Close clears the failure and tells the opener (the dialog closes, so the form stops holding its Escape)', () => {
    const onClose = vi.fn();
    const b = failed({ message: 'map.notInTab', reload: false, onClose });
    const alert = b.render() as React.ReactElement<{ onClose?: () => void }>;
    alert.props.onClose!();
    expect(b.setState).toHaveBeenCalledWith({ failed: false });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('never reloads the page from that path', () => {
    const reload = vi.fn();
    vi.stubGlobal('location', { reload });
    try {
      const html = withoutStyles(renderHtml(<>{failed({ message: 'map.loadFailed', reload: false, onClose: vi.fn() }).render()}</>));
      expect(html).toContain('The map couldn&#x27;t load. Check your connection.');
      expect(reload).not.toHaveBeenCalled();
    } finally { vi.unstubAllGlobals(); }
    const source = readFileSync(new URL('./LazyBoundary.tsx', import.meta.url), 'utf8');
    const inline = source.slice(source.indexOf('export function LazyFailedInline'), source.indexOf('type Props'));
    expect(inline).not.toContain('reload');
  });

  it('without an opener (the phone map) shows the message with Refresh and no Close, and reloads only when pressed', () => {
    const reload = vi.fn();
    vi.stubGlobal('location', { reload });
    try {
      const html = withoutStyles(renderHtml(<>{failed({ message: 'map.loadFailed', reload: false }).render()}</>));
      expect(html).toContain('The map couldn&#x27;t load. Check your connection.');
      expect(html).toContain('Refresh');
      expect(html).not.toContain('Close');
      expect(html).not.toContain('role="alert"');
      expect(reload).not.toHaveBeenCalled();
    } finally { vi.unstubAllGlobals(); }
  });

  it('is what the picker dialog uses, wired to its own Close', async () => {
    const { PickDialog } = await import('@/pages/map/PositionButtons');
    const onClose = vi.fn();
    const el = PickDialog({ opened: true, onClose, start: null, mode: 'point', onPick: vi.fn() }) as React.ReactElement<{ message: string; reload: boolean; onClose: () => void }>;
    expect([el.props.message, el.props.reload, el.props.onClose]).toEqual(['map.notInTab', false, onClose]);
    expect(PickDialog({ opened: false, onClose, start: null, mode: 'point', onPick: vi.fn() })).toBeNull();
  });
});
