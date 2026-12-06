import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { SpotFields } from './SpotFields';

const view = (over: Partial<Parameters<typeof SpotFields>[0]> = {}) => withoutStyles(renderHtml(
  <SpotFields linear from="" to="" onFrom={() => {}} onTo={() => {}} spot={{ lat: 30.1, lng: 31.2 }} onRemoveSpot={() => {}} {...over} />));

describe('chainage and the spot on the forms', () => {
  it('shows Chainage (km) From and To for a linear asset, and the spot as "Marked on the map" with Remove', () => {
    const html = view();
    expect(html).toContain('Chainage (km)');
    expect(html).toContain('>From<');
    expect(html).toContain('>To<');
    expect(html).toContain('Marked on the map');
    expect(html).toContain('>Remove<');
  });
  it('shows no chainage for an asset that is not linear, and no spot line without a spot', () => {
    const html = view({ linear: false, spot: null });
    expect(html).not.toContain('Chainage');
    expect(html).not.toContain('Marked on the map');
  });
  it("carries the chainage tooltip", () => {
    expect(view()).toContain('Distance along the line from its start, in kilometres.');
  });
});
