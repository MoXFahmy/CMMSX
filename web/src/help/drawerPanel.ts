import { useEffect, useRef } from 'react';
import { isTyping, type KeyTarget } from './shell/keys';
import { HELP_DRAWER } from './shell/panel';

/**
 * The drawer beside the page (desktop, fix rounds 2 to 4): it has no focus trap and no Esc of Mantine's own, so this part of the lazy drawer
 * moves focus in when it opens, closes it on Esc and gives focus back to what opened it. The shell only remembers the opener (openerFor in
 * shell/panel.ts), so none of this is in the first load. The decisions are pure, for tests without a DOM; the hooks read the page.
 */

/** What else can be open on a page and take Esc for itself: Mantine's modals and confirms, popovers, menus and dropdown lists. */
export const OTHER_OPEN = '[role=dialog],[role=alertdialog],[role=menu],[role=listbox]';
/** The drawer's search field (SearchBox), where focus goes when the drawer opens on This screen. */
export const SEARCH_FIELD = 'input[data-help="help.search"]';
/** The drawer's own dialog (Mantine gives it tabIndex -1), where focus goes when there is no search field: a guide, or still loading. */
export const DRAWER_DIALOG = 'section[role=dialog]';

/** What Esc needs besides the event; the drawer reads it from the page. */
export type EscState = {
  /** The key's target is inside the help drawer. */
  inHelp: boolean;
  /** Something else is open on the page (a dialog, a confirm, a popover, a menu, a dropdown list) and takes Esc for itself. */
  otherOpen: boolean;
};

/**
 * D26 with the drawer beside the page: true when Esc closes it. Always from inside the drawer, even from its search field. From the page,
 * only when the person is not typing (isTyping, the same fields as the help key) and nothing else on the page is open. The listener that
 * asks is on only while the drawer is open beside the page; on a phone-sized window the drawer is a full-width modal with Mantine's Esc.
 */
export function shouldCloseHelp(e: { key: string; isComposing?: boolean; target: KeyTarget }, s: EscState): boolean {
  if (e.key !== 'Escape' || e.isComposing) return false;
  return s.inHelp || (!isTyping(e.target) && !s.otherOpen);
}

/**
 * One key press while the drawer is open beside the page: the page is read (`readPage`, which looks for other dialogs) only for an Esc, and
 * the drawer closes when shouldCloseHelp says so.
 */
export function handlePanelKey(e: { key: string; isComposing?: boolean; target: KeyTarget }, readPage: () => EscState, close: () => void): void {
  if (e.key !== 'Escape' || e.isComposing) return;
  if (shouldCloseHelp(e, readPage())) close();
}

/** What the rules need of an element: whether it sits inside a selector, and whether it is shown. A fake in tests. */
export type PageElement = { closest?(selector: string): unknown; getClientRects?(): { length: number } };

/** True when one of `found` (the page's OTHER_OPEN elements) is shown and is not part of the help drawer. */
export function otherOpen(found: Iterable<PageElement>): boolean {
  for (const el of found) if (!el.closest?.(HELP_DRAWER) && (el.getClientRects?.().length ?? 1) > 0) return true;
  return false;
}

/** The drawer's root as the opening rule needs it. A fake in tests. */
export type DrawerRoot<T> = { contains(node: unknown): boolean; querySelector(selector: string): T | null };

/**
 * Where focus goes once the drawer beside the page has opened: nowhere when there is no drawer or focus is already inside it, else its
 * search field, else its dialog.
 */
export function focusOnOpen<T>(root: DrawerRoot<T> | null, active: unknown): T | null {
  if (!root || root.contains(active)) return null;
  return root.querySelector(SEARCH_FIELD) ?? root.querySelector(DRAWER_DIALOG);
}

/**
 * Where focus goes when the drawer closes: back to the opener while it is still on the page and focus was in the drawer or nowhere.
 * Focus the person has moved to the page stays there (null).
 */
export function focusOnClose<T extends { isConnected: boolean }>(opener: T | null, focusInHelpOrNowhere: boolean): T | null {
  return opener && opener.isConnected && focusInHelpOrNowhere ? opener : null;
}

const inHelp = (el: Element) => el.closest(HELP_DRAWER) !== null;

/**
 * Moves focus into the drawer beside the page (focusOnOpen). It sits inside the drawer, whose content Mantine mounts each time it opens, so it
 * runs once per opening and never on a later render. Not Mantine's onEnterTransitionEnd: the lazy drawer first mounts already open, with no
 * transition, so that would miss the first opening. preventScroll keeps the sliding drawer's box from scrolling to the field mid-slide.
 */
export function FocusOnOpen(): null {
  useEffect(() => {
    const target = focusOnOpen<Element>(document.querySelector(HELP_DRAWER), document.activeElement);
    if (target instanceof HTMLElement) target.focus({ preventScroll: true });
  }, []);
  return null;
}

/**
 * Esc and giving focus back while the drawer is beside the page (`panel`). The Esc listener is on only while the drawer is open there, is
 * removed when it shuts or the drawer unmounts, and reads the page only for an Esc (handlePanelKey). When the drawer shuts, focus goes back to `opener()` (the
 * shell's) by focusOnClose; the drawer's content is still on the page then, so focus that was in it still is.
 */
export function usePanelKeys({ opened, panel, close, opener }: { opened: boolean; panel: boolean; close: () => void; opener: () => HTMLElement | null }): void {
  useEffect(() => {
    if (!opened || !panel) return;
    const onKey = (e: KeyboardEvent) => {
      const el = e.target instanceof Element ? e.target : null;
      const readPage = () => ({ inHelp: el !== null && inHelp(el), otherOpen: otherOpen(document.querySelectorAll(OTHER_OPEN)) });
      handlePanelKey({ key: e.key, isComposing: e.isComposing, target: el as unknown as KeyTarget }, readPage, close);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [opened, panel, close]);
  const was = useRef(opened);
  useEffect(() => {
    if (was.current && !opened && panel) {
      const active = document.activeElement;
      focusOnClose(opener(), !active || active === document.body || inHelp(active))?.focus();
    }
    was.current = opened;
  }, [opened, panel, opener]);
}
