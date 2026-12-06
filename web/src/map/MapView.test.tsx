import { describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import '@/i18n';
import i18n from '@/i18n';
import { controlCorner, FallbackBanner, MapView } from './MapView';

// The map itself needs WebGL: these tests render on the server, where effects (and so MapLibre) never run.
vi.mock('./load', () => ({ loadMapLibre: () => { throw new Error('MapLibre must not load while rendering'); } }));

describe('map view', () => {
  it('renders a box for the map without loading MapLibre', () => {
    const html = withoutStyles(renderHtml(<MapView styleUrl="https://tiles.openfreemap.org/styles/liberty" h={400} />));
    expect(html).toContain('data-map-view');
    expect(html).not.toContain('The map background couldn');
  });

  it('shows the fallback banner with Try again (C24)', () => {
    const html = renderHtml(<FallbackBanner onRetry={() => {}} />);
    expect(html).toContain('The map background couldn&#x27;t load. Points and the list still work.');
    expect(html).toContain('Try again');
  });

  it('has the banner in Arabic', async () => {
    await i18n.changeLanguage('ar');
    try {
      const html = renderHtml(<FallbackBanner onRetry={() => {}} />);
      expect(html).toContain('تعذّر تحميل خلفية الخريطة. النقاط والقائمة ما زالت تعمل.');
      expect(html).toContain('حاول مرة أخرى');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('puts the zoom buttons on the far side from the text: top right in English, top left in Arabic (review of Task 12)', () => {
    expect(controlCorner('ltr')).toBe('top-right');
    expect(controlCorner('rtl')).toBe('top-left');
  });

  it('can leave the banner to the page that listens for the fallback', () => {
    const html = withoutStyles(renderHtml(<MapView styleUrl="https://tiles.openfreemap.org/styles/liberty" banner={false} onFallback={() => {}} />));
    expect(html).toContain('data-map-view');
  });
});
