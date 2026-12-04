import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { HeatMapView } from './AssetHealthPage';

const cells = [] as { consequence: number; likelihood: number; count: number }[];
for (let l = 1; l <= 5; l++) for (let c = 1; c <= 5; c++) cells.push({ consequence: c, likelihood: l, count: 0 });
const set = (c: number, l: number, count: number) => { cells.find((x) => x.consequence === c && x.likelihood === l)!.count = count; };
set(5, 5, 12); set(1, 1, 40); set(3, 3, 6); set(2, 5, 3);

const map = { asOf: '2026-12-03', cells, bands: { low: 40, medium: 6, high: 3, veryHigh: 12 }, notScored: 9 };
const view = () => withoutStyles(renderHtml(<HeatMapView map={map} onCell={() => {}} />));

describe('heat map (0.37.0)', () => {
  it('shows a 5 by 5 grid of cells with their counts', () => {
    const html = view();
    expect((html.match(/data-cell="/g) ?? []).length).toBe(25);
    expect(html).toContain('>12<');
    expect(html).toContain('>40<');
  });
  it('colours each cell by its risk band', () => {
    const html = view();
    expect(html).toMatch(/data-cell="5-5"[^>]*data-band="veryHigh"/);
    expect(html).toMatch(/data-cell="1-1"[^>]*data-band="low"/);
    expect(html).toMatch(/data-cell="3-3"[^>]*data-band="medium"/);
    expect(html).toMatch(/data-cell="2-5"[^>]*data-band="high"/);
  });
  it('shows the counts per band, the assets not scored and the as-of date', () => {
    const html = view();
    expect(html).toContain('Very high');
    expect(html).toContain('9 assets are not scored');
    expect(html).toContain('03 Dec 2026');
  });
  it('puts likelihood 5 on the top row', () => {
    const html = view();
    expect(html.indexOf('data-cell="1-5"')).toBeLessThan(html.indexOf('data-cell="1-1"'));
  });
  it('says so when nothing has been calculated yet', () => {
    const html = withoutStyles(renderHtml(<HeatMapView map={{ asOf: null, cells, bands: { low: 0, medium: 0, high: 0, veryHigh: 0 }, notScored: 0 }} onCell={() => {}} />));
    expect(html).toContain('Not calculated yet');
  });
});
