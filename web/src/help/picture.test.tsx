import i18n from '@/i18n';
import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { registerHelpWords } from './registerWords';
import { Shot } from './Shot';
import enWords from './words/en.json';

// B1: the help words load with help; the loader registers them before a guide renders, and here the test does.
registerHelpWords(i18n, 'en', enWords);

const SHOT = { url: '/help/pictures/en/wo-close-1.webp', w: 1600, h: 1000, scale: 2, boxes: {} };
const STEP = 'Press Close work order.';
const buttons = (html: string) => [...html.matchAll(/<button\b([^>]*)>([\s\S]*?)<\/button>/g)].map((m) => ({ tag: m[1], inner: m[2] }));

describe('a step picture (Shot.tsx, fix round 1)', () => {
  const html = renderHtml(<Shot shot={SHOT} n={1} alt={STEP} dir="ltr" />);

  it('keeps the step text as the picture\'s alt, outside any button', () => {
    expect(html).toMatch(/<img[^>]*alt="Press Close work order\."/);
    for (const b of buttons(html)) {
      expect(b.inner).not.toContain('<img');
      expect(b.inner).not.toContain(STEP);
    }
  });

  it('opens the picture full size from one small button of its own: no div inside it, and its own name', () => {
    const [zoom, ...others] = buttons(html);
    expect(others).toEqual([]);
    expect(zoom.inner).not.toMatch(/<div\b/);
  });

  it('names the button with the step\'s number, so each picture\'s button is told apart (fix round 4)', () => {
    expect(buttons(html)[0].tag).toContain('aria-label="Show the picture of step 1 full size"');
    const third = renderHtml(<Shot shot={SHOT} n={3} alt={STEP} dir="ltr" />);
    expect(buttons(third)[0].tag).toContain('aria-label="Show the picture of step 3 full size"');
  });

  it('puts the button below the picture, never over it where it could hide a highlighted control (fix round 4)', () => {
    const imgAt = html.indexOf('<img');
    const imgBox = html.lastIndexOf('<div', imgAt);
    const boxEnd = html.indexOf('</div>', imgAt); // the picture's box holds the picture and its highlight only
    expect(html.indexOf('<button')).toBeGreaterThan(boxEnd);
    expect(html.slice(imgBox, boxEnd)).not.toContain('<button');
    expect(buttons(html)[0].tag).not.toMatch(/position:\s*absolute/);
  });

  it('lets a mouse click on the picture open it too, without putting the picture in the tab order (fix round 4)', () => {
    const img = html.match(/<img\b[^>]*>/)![0];
    expect(img).toContain('cursor:zoom-in');
    expect(img).not.toMatch(/tabindex|role=/);
  });

  it('shows no button for a picture this build does not carry', () => {
    const missing = renderHtml(<Shot shot={{ ...SHOT, url: null }} n={1} alt={STEP} dir="ltr" />);
    expect(missing).toContain('Picture not on this phone yet');
    expect(buttons(missing)).toEqual([]);
  });
});
