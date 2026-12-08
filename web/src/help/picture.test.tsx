import i18n from '@/i18n';
import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { registerHelpWords } from './registerWords';
import { Shot, ShotView } from './Shot';
import arWords from './words/ar.json';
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
    expect(missing).toContain('Picture not available');
    expect(buttons(missing)).toEqual([]);
  });
});

describe('a picture that failed to load (Task 5 fix round 1, M1 and M4)', () => {
  const view = (failedUrl: string | null, on?: 'desktop' | 'phone', url: string | null = SHOT.url) =>
    renderHtml(<ShotView shot={{ ...SHOT, url }} n={1} alt={STEP} dir="ltr" on={on} failedUrl={failedUrl} onFailed={() => {}} />);
  const AR = '/help/pictures/ar/wo-close-1.webp';

  it('is a grey box while its own URL is the one that failed', () => {
    const html = view(SHOT.url, 'phone');
    expect(html).toContain('Picture not on this phone yet');
    expect(html).not.toContain('<img');
  });

  it('tries the step\'s other picture again, as after "Read in العربية", and shows any picture nothing failed for', () => {
    expect(view(SHOT.url, 'phone', AR)).toContain(`src="${AR}"`);
    expect(view(null, 'phone')).toContain(`src="${SHOT.url}"`);
  });

  it('says "not on this phone yet" on the phone and "not available" on the desktop, failed or not shipped', () => {
    expect(view(SHOT.url, 'phone')).toContain('Picture not on this phone yet');
    expect(view(null, 'phone', null)).toContain('Picture not on this phone yet');
    for (const html of [view(SHOT.url, 'desktop'), view(SHOT.url), view(null, 'desktop', null)]) {
      expect(html).toContain('Picture not available');
      expect(html).not.toContain('this phone');
    }
  });

  it('has the desktop word in both languages\' help words', () => {
    expect(enWords.pictureUnavailable).toBe('Picture not available');
    expect(arWords.pictureUnavailable).toBe('الصورة غير متاحة');
  });
});
