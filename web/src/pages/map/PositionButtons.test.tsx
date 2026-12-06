import { describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import '@/i18n';
import { PositionButtons } from './PositionButtons';

/** 0.42.0 (§2): the buttons under a position's latitude and longitude. The dialog (a lazy chunk) is not even asked for until Pick on map is pressed. */
const view = (props: Partial<Parameters<typeof PositionButtons>[0]> = {}) =>
  withoutStyles(renderHtml(<PositionButtons start={null} hasPosition={false} onPicked={vi.fn()} {...props} />));

describe('position buttons', () => {
  it('has Pick on map alone for a site', () => {
    const html = view();
    expect(html).toContain('Pick on map');
    expect(html).not.toContain('Use my position');
    expect(html).not.toContain('Clear');
  });

  it('adds Use my position for a place, and Clear once there is a position to clear', () => {
    expect(view({ gps: true })).toContain('Use my position');
    expect(view({ gps: true, onClear: vi.fn() })).not.toContain('>Clear<');
    expect(view({ gps: true, hasPosition: true })).not.toContain('>Clear<');
    const html = view({ gps: true, hasPosition: true, onClear: vi.fn() });
    expect(html).toContain('>Clear<');
  });
});
