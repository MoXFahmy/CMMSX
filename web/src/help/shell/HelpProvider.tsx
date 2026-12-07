import { useQueryClient } from '@tanstack/react-query';
import { createContext, lazy, Suspense, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { LazyBoundary } from '@/components/LazyBoundary';
import i18n from '@/i18n';
import { shouldOpenHelp, type KeyTarget } from './keys';

export type HelpApi = {
  /** Opens the drawer (or the phone's sheet): on a guide, which also becomes the pinned one, or on "This screen". */
  open(guideId?: string): void;
  close(): void;
  opened: boolean;
  /** The guide shown in the drawer, or null for "This screen". */
  guideId: string | null;
  /** The last guide opened, kept on top of the drawer while it is one of the screen's guides. */
  pinned: string | null;
  variant: 'desktop' | 'phone';
};

const HelpContext = createContext<HelpApi | null>(null);
// Loaded the first time help opens, so the first page never carries the drawer, the pictures' code or the search (D2).
const HelpDrawer = lazy(() => import('../HelpDrawer'));
const TechHelpSheet = lazy(() => import('../tech/TechHelpSheet'));

/**
 * The help shell (in the first load): the open state, the `?` / F1 key on the whole window and, once help has been opened, the lazy drawer
 * (desktop) or bottom sheet (phone). Esc is the drawer's own.
 */
export function HelpProvider({ variant, children }: { variant: 'desktop' | 'phone'; children: ReactNode }) {
  const [opened, setOpened] = useState(false);
  const [guideId, setGuideId] = useState<string | null>(null);
  const [pinned, setPinned] = useState<string | null>(null);
  const [loaded, setLoaded] = useState(false);
  const client = useQueryClient();
  const open = useCallback((id?: string) => {
    setGuideId(id ?? null);
    if (id) setPinned(id);
    setOpened(true);
    setLoaded(true);
    // The help content starts downloading now, alongside the drawer's own file, not once the drawer has loaded and asks for it. Still only
    // when help opens (D2): content.ts and the language module stay out of the first load. A failure here shows in the drawer.
    void import('../content').then((m) => m.prefetchHelp(client, i18n.language)).catch(() => { /* the drawer's own query reports it */ });
  }, [client]);
  const close = useCallback(() => setOpened(false), []);
  // Close on the failure alert also unloads the lazy part, so a file that failed is tried again only when help is opened again.
  const dismissFailure = useCallback(() => { setOpened(false); setLoaded(false); }, []);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const target = e.target instanceof Element ? (e.target as unknown as KeyTarget) : null;
      if (!shouldOpenHelp({ key: e.key, code: e.code, shiftKey: e.shiftKey, ctrlKey: e.ctrlKey, metaKey: e.metaKey, altKey: e.altKey, target })) return;
      if (e.key === 'F1') e.preventDefault(); // the browser's own help
      open();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open]);
  const api = useMemo<HelpApi>(() => ({ open, close, opened, guideId, pinned, variant }), [open, close, opened, guideId, pinned, variant]);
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
