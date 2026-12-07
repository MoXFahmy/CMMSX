/**
 * What the shell keeps for the drawer beside the page (desktop): the marker on the drawer's root and the element that opened help. Moving
 * focus in, Esc and giving focus back load with the drawer (../drawerPanel.ts), out of the first page.
 */

/** The help drawer's root carries this attribute (HelpDrawer.tsx). */
export const HELP_DRAWER = '[data-help-drawer]';

/**
 * The element to give focus back to when the drawer closes. While help is open the first one is kept (opening another guide from inside
 * the drawer keeps it); otherwise it is the element that opened help, unless that is nothing, the page body or part of help (`skip`).
 */
export function openerFor<T>(alreadyOpen: boolean, current: T | null, active: T | null, skip: (el: T) => boolean): T | null {
  if (alreadyOpen) return current;
  return active && !skip(active) ? active : null;
}
