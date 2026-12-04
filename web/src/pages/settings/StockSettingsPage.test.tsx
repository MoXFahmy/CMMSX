import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { StockSettingsView } from './StockSettingsPage';
import { DEFAULT_DRAFT } from './stockSettings';

const view = (over: Partial<Parameters<typeof StockSettingsView>[0]> = {}) => withoutStyles(renderHtml(
  <StockSettingsView draft={DEFAULT_DRAFT} errors={{}} busy={null} outcome={null} canRecalculate onChange={() => {}} onSave={() => {}} onRecalculate={() => {}} {...over} />));

describe('Settings > Stock optimisation', () => {
  it('shows a service level for each of the four classes', () => {
    const html = view();
    for (const c of ['Low', 'Medium', 'High', 'Critical']) expect(html).toContain(`Service level for ${c}`);
  });
  it('shows the fields, with Save and Recalculate now', () => {
    const html = view();
    for (const w of ['Months of history', 'Default delivery time', 'Order cover', 'Cost of placing an order', 'Holding cost', 'Slow-moving after', 'Obsolete after', 'Critical spare minimum',
      'Class of parts not used on an asset', 'Changes need approval', '>Recalculate now<', '>Save<']) expect(html).toContain(w);
  });
  it('hides Recalculate now without inventory.manage', () => {
    expect(view({ canRecalculate: false })).not.toContain('>Recalculate now<');
  });
  it('shows a field error in words, with the values it names', () => {
    const html = view({ errors: { slowMovingDays: { key: 'errSlowHistory', values: { days: 180 } } } });
    expect(html).toContain('Must be at most 180 days');
  });
  it('says what a recalculation did', () => {
    expect(view({ outcome: { levels: 120, withNumbers: 90, seconds: 1.2 } })).toContain('120 levels calculated, 90 with recommended numbers.');
  });
});
