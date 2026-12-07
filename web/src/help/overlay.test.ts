import { describe, expect, it } from 'vitest';
import { overlayFor } from './overlay';
import type { ShotRef } from './types';

/** A phone picture taken at DPR 2 (360 × 780 CSS pixels): boxes are in picture pixels (D23). */
const phone: ShotRef = { url: '/assets/help/x.webp', w: 720, h: 1560, scale: 2, boxes: { 'tech.job.start': [100, 200, 300, 96], 'tech.corner': [0, 0, 10, 10] } };

describe('the highlight over a picture (Review Focus 4, test 16)', () => {
  it('scales the box from picture pixels to the shown width and grows it by 4 px', () => {
    expect(overlayFor(phone, 'tech.job.start', 1, 360, 'ltr')?.box).toEqual({ left: 46, top: 96, width: 158, height: 56 });
    expect(overlayFor(phone, 'tech.job.start', 1, 720, 'ltr')?.box).toEqual({ left: 96, top: 196, width: 308, height: 104 });
  });

  it('centres the 22 px badge on the start-top corner: top-left in English, top-right in Arabic', () => {
    expect(overlayFor(phone, 'tech.job.start', 2, 360, 'ltr')).toEqual({ n: 2, box: { left: 46, top: 96, width: 158, height: 56 }, badge: { top: 85, left: 35 } });
    const rtl = overlayFor(phone, 'tech.job.start', 2, 360, 'rtl');
    expect(rtl?.badge).toEqual({ top: 85, right: 360 - (46 + 158) - 11 });
    expect(rtl?.badge.right).toBe(145);
    expect(rtl?.badge.left).toBeUndefined();
  });

  it('keeps the badge on the picture at its edges', () => {
    expect(overlayFor(phone, 'tech.corner', 1, 360, 'ltr')?.badge).toEqual({ top: 0, left: 0 });
    const wide: ShotRef = { ...phone, boxes: { 'tech.edge': [710, 0, 10, 10] } };
    expect(overlayFor(wide, 'tech.edge', 1, 720, 'rtl')?.badge).toEqual({ top: 0, right: 0 });
  });

  it('gives nothing for an anchor without a box', () => {
    expect(overlayFor(phone, 'tech.job.missing', 1, 360, 'ltr')).toBeNull();
  });
});
