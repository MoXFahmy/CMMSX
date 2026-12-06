import { afterEach, describe, expect, it } from 'vitest';
import { renderSeeded, withoutStyles } from '@/test/render';
import i18n from '@/i18n';
import { AlongTheLine, itemTitle, type Defects } from './AlongTheLine';

/** 0.42.0 (§7): the "Along the line" strip of a linear asset: ticks and bars from start to end, red while open, grey when closed, left to right in both languages. */
const answer: Defects = {
  startKm: 0, endKm: 12.5,
  items: [
    ['workOrder', 'w1', 'WO-1', 'Leak at joint', 7.25, null, 'Open', false],
    ['workOrder', 'w2', 'WO-2', 'Patch', 3.1, 3.4, 'Completed', true],
    ['request', 'r1', 'REQ-1', 'Wet ground', 20, null, 'New', false],
  ],
};
const strip = (data: Defects = answer) => withoutStyles(renderSeeded(<AlongTheLine assetId="a1" />, [[['asset', 'a1', 'defects'], data]]));

describe('along the line', () => {
  afterEach(async () => { await i18n.changeLanguage('en'); });

  it('shows the title, the range, and a link per defect inside the range', () => {
    const html = strip();
    expect(html).toContain('Along the line');
    expect(html).toContain('0.000 km');
    expect(html).toContain('12.500 km');
    expect(html).toContain('href="/work-orders/w1"');
    expect(html).toContain('href="/work-orders/w2"');
    expect(html).not.toContain('REQ-1'); // 20 km is past the end of the range
  });

  it('places a point at its share of the line, a stretch with its width, and runs left to right', () => {
    const html = strip();
    expect(html).toContain('dir="ltr"');
    expect(html).toMatch(/aria-label="WO-1[^"]*"[^>]*style="[^"]*left:58%/);
    expect(html).toMatch(/aria-label="WO-2[^"]*"[^>]*style="[^"]*left:24.8%[^"]*width:2.4%/);
  });

  it('says what each defect is: number, title and its chainage as "At 7.250 km" or "3.100–3.400 km (300 m)"', () => {
    const t = i18n.getFixedT('en');
    expect(itemTitle(answer.items[0], t)).toBe('WO-1 · Leak at joint · At 7.250 km');
    expect(itemTitle(answer.items[1], t)).toBe('WO-2 · Patch · 3.100–3.400 km (300 m)');
    const ar = i18n.getFixedT('ar');
    expect(itemTitle(answer.items[0], ar)).toBe('WO-1 · Leak at joint · عند 7.250 كم');
    expect(itemTitle(answer.items[1], ar)).toBe('WO-2 · Patch · 3.100–3.400 كم (300 م)');
  });

  it('keeps the strip left to right in Arabic and names the closed legend in the word table\'s words', async () => {
    await i18n.changeLanguage('ar');
    const html = strip();
    expect(html).toContain('على امتداد الخط');
    expect(html).toContain('dir="ltr"');
    expect(html).toContain('أُغلق خلال آخر 12 شهراً');
  });

  it('opens a request defect itself, not the requests list (final review F10)', () => {
    const inRange: Defects = { ...answer, items: [['request', 'r1', 'REQ-1', 'Wet ground', 4, null, 'New', false]] };
    expect(strip(inRange)).toContain('href="/work-requests?open=r1"');
    expect(strip(inRange)).not.toContain('href="/work-requests"');
  });

  it('shows nothing for an asset that is not linear', () => {
    expect(strip({ startKm: null, endKm: null, items: [] })).toBe('');
  });
});
