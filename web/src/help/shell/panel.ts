/**
 * The drawer beside the page (desktop, fix round 2): it has no focus trap and no Esc of Mantine's own, so the shell tells focus inside
 * the drawer from focus on the page, sees what else is open, and gives focus back to whatever opened help. The DOM reading stays in
 * HelpProvider; these are the decisions, testable without a DOM.
 */

/** The help drawer's root carries this attribute (HelpDrawer.tsx). */
export const HELP_DRAWER = '[data-help-drawer]';

/** What else can be open on a page and take Esc for itself: Mantine's modals and confirms, popovers, menus and dropdown lists. */
export const OTHER_OPEN = '[role=dialog],[role=alertdialog],[role=menu],[role=listbox]';

/** What the rules need of an element: whether it sits inside a selector, and whether it is shown. A fake in tests. */
export type PageElement = { closest?(selector: string): unknown; getClientRects?(): { length: number } };

/** True when one of `found` (the page's OTHER_OPEN elements) is shown and is not part of the help drawer. */
export function otherOpen(found: Iterable<PageElement>): boolean {
  for (const el of found) if (!el.closest?.(HELP_DRAWER) && (el.getClientRects?.().length ?? 1) > 0) return true;
  return false;
}

/**
 * The element to give focus back to when the drawer closes. While help is open the first one is kept (opening another guide from inside
 * the drawer keeps it); otherwise it is the element that opened help, unless that is nothing, the page body or part of help (`skip`).
 */
export function openerFor<T>(alreadyOpen: boolean, current: T | null, active: T | null, skip: (el: T) => boolean): T | null {
  if (alreadyOpen) return current;
  return active && !skip(active) ? active : null;
}

/**
 * Where focus goes when the drawer closes: back to the opener while it is still on the page and focus was in the drawer or nowhere.
 * Focus the person has moved to the page stays there (null).
 */
export function focusOnClose<T extends { isConnected: boolean }>(opener: T | null, focusInHelpOrNowhere: boolean): T | null {
  return opener && opener.isConnected && focusInHelpOrNowhere ? opener : null;
}
