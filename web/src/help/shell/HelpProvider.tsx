import { useMediaQuery } from '@mantine/hooks';
import { useQueryClient } from '@tanstack/react-query';
import { createContext, lazy, Suspense, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { PHONE_QUERY } from '@/components/breakpoints';
import { LazyBoundary } from '@/components/LazyBoundary';
import i18n from '@/i18n';
import { shouldOpenHelp, type KeyTarget } from './keys';
import { HELP_DRAWER, openerFor } from './panel';

export type HelpApi = {
  /**
   * Opens the drawer (or the phone's sheet): on a guide, which also becomes the pinned one, or on "This screen". `from` is the control
   * that opened it (focus goes back there on close); by default the focused element.
   */
  open(guideId?: string, from?: HTMLElement | null): void;
  close(): void;
  opened: boolean;
  /** The guide shown in the drawer, or null for "This screen". */
  guideId: string | null;
  /** The last guide opened, kept on top of the drawer while it is one of the screen's guides. */
  pinned: string | null;
  variant: 'desktop' | 'phone';
  /**
   * True while the drawer sits beside the page (a desktop window wider than a phone): the drawer then moves focus in, closes on Esc and gives
   * focus back itself (drawerPanel.ts). False on a phone-sized window, where the drawer is a full-width modal and Mantine does all three.
   */
  panel: boolean;
  /** The element that opened help, kept after it shuts; the drawer gives focus back to it. */
  opener(): HTMLElement | null;
};

const HelpContext = createContext<HelpApi | null>(null);
// Loaded the first time help opens, so the first page never carries the drawer, the pictures' code or the search (D2).
const HelpDrawer = lazy(() => import('../HelpDrawer'));
const TechHelpSheet = lazy(() => import('../tech/TechHelpSheet'));

/** True for an element inside the help drawer. */
const inHelp = (el: Element) => el.closest(HELP_DRAWER) !== null;

/**
 * The help shell (in the first load): the open state, the `?` / F1 key on the whole window, the element that opened help and, once help has
 * been opened, the lazy drawer (desktop) or bottom sheet (phone). Esc and focus for the drawer beside the page load with the drawer.
 */
export function HelpProvider({ variant, children }: { variant: 'desktop' | 'phone'; children: ReactNode }) {
  const [opened, setOpened] = useState(false);
  const [guideId, setGuideId] = useState<string | null>(null);
  const [pinned, setPinned] = useState<string | null>(null);
  const [loaded, setLoaded] = useState(false);
  const client = useQueryClient();
  const phoneSized = useMediaQuery(PHONE_QUERY) ?? false;
  const panel = variant === 'desktop' && !phoneSized;
  // What open() and the drawer read without re-subscribing: open or not, and the element that opened help.
  const now = useRef<{ opened: boolean; opener: HTMLElement | null }>({ opened: false, opener: null });
  const open = useCallback((id?: string, from?: HTMLElement | null) => {
    const s = now.current;
    const active = from ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null);
    s.opener = openerFor(s.opened, s.opener, active, (el) => el === document.body || inHelp(el));
    s.opened = true;
    setGuideId(id ?? null);
    if (id) setPinned(id);
    setOpened(true);
    setLoaded(true);
    // The help content starts downloading now, alongside the drawer's own file, not once the drawer has loaded and asks for it. Still only
    // when help opens (D2): content.ts and the language module stay out of the first load. A failure here shows in the drawer.
    void import('../content').then((m) => m.prefetchHelp(client, i18n.language)).catch(() => { /* the drawer's own query reports it */ });
  }, [client]);
  const opener = useCallback(() => now.current.opener, []);
  const close = useCallback(() => { now.current.opened = false; setOpened(false); }, []);
  // Close on the failure alert also unloads the lazy part, so a file that failed is tried again only when help is opened again. The drawer
  // that would give focus back never loaded, so the opener gets it from here.
  const dismissFailure = useCallback(() => {
    close();
    setLoaded(false);
    const back = now.current.opener;
    if (back?.isConnected) back.focus();
  }, [close]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const target = (e.target instanceof Element ? e.target : null) as unknown as KeyTarget;
      if (shouldOpenHelp({ key: e.key, code: e.code, shiftKey: e.shiftKey, ctrlKey: e.ctrlKey, metaKey: e.metaKey, altKey: e.altKey, target })) {
        if (e.key === 'F1') e.preventDefault(); // the browser's own help
        open();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open]);
  const api = useMemo<HelpApi>(() => ({ open, close, opened, guideId, pinned, variant, panel, opener }), [open, close, opened, guideId, pinned, variant, panel, opener]);
  return (
    <HelpContext.Provider value={api}>
      {children}
      {loaded && (
        // A help file that can't load shows a small alert with Close, never a blank app (the drawer itself is in a portal).
        <div style={{ position: 'fixed', insetInlineEnd: 16, bottom: 16, zIndex: 400, maxWidth: 360 }}>
          <LazyBoundary message="help.loadFailed" reload={false} onClose={dismissFailure}>
            <Suspense fallback={null}>{variant === 'phone' ? <TechHelpSheet /> : <HelpDrawer />}</Suspense>
          </LazyBoundary>
        </div>
      )}
    </HelpContext.Provider>
  );
}

/** The help shell's state; inside HelpProvider only. */
export function useHelp(): HelpApi {
  const ctx = useContext(HelpContext);
  if (!ctx) throw new Error('useHelp must be used inside HelpProvider');
  return ctx;
}
