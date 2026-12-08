import type { ShotRef } from './types';

export type Overlay = { n: number; box: { left: number; top: number; width: number; height: number }; badge: { top: number; left?: number; right?: number } };

/** The highlight grows 4 px past the control on every side; the numbered badge is 22 px across. */
const GROW = 4;
const HALF_BADGE = 11;

/**
 * The highlight of `anchor` over a picture shown `displayWidth` CSS pixels wide (Review Focus 4). Boxes are in picture pixels (D23), so the
 * scale is the shown width over the picture's width. The badge is centred on the box's start-top corner: top-left in English, top-right in
 * Arabic (`right` is measured from the picture's right edge), kept on the picture. Null when the picture has no box for the anchor.
 */
export function overlayFor(shot: ShotRef, anchor: string, n: number, displayWidth: number, dir: 'ltr' | 'rtl'): Overlay | null {
  const b = Object.prototype.hasOwnProperty.call(shot.boxes, anchor) ? shot.boxes[anchor] : undefined;
  if (!b) return null;
  const scale = displayWidth / shot.w;
  const [x, y, w, h] = b;
  const box = { left: x * scale - GROW, top: y * scale - GROW, width: w * scale + 2 * GROW, height: h * scale + 2 * GROW };
  const top = Math.max(0, box.top - HALF_BADGE);
  const badge = dir === 'rtl'
    ? { top, right: Math.max(0, displayWidth - (box.left + box.width) - HALF_BADGE) }
    : { top, left: Math.max(0, box.left - HALF_BADGE) };
  return { n, box, badge };
}
