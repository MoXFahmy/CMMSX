/** The left menu rail's width in the two modes (px): full with labels, collapsed to icons only. */
export const RAIL_WIDTH = { full: 248, collapsed: 64 } as const;

const KEY = 'cmx.rail.collapsed';

/** Whether this person collapsed the menu rail to icons. Remembered on this device; false when storage is blocked. */
export function railCollapsed(): boolean {
  try { return localStorage.getItem(KEY) === '1'; } catch { return false; }
}

export function setRailCollapsed(v: boolean): void {
  try { localStorage.setItem(KEY, v ? '1' : '0'); } catch { /* private mode: the choice just isn't remembered */ }
}
