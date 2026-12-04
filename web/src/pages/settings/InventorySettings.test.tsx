import { describe, expect, it } from 'vitest';
import '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderHtml, withoutStyles } from '@/test/render';
import { InventorySettingsView, type InventoryDraft } from './InventorySettings';

const draft: InventoryDraft = {
  cycleCounting: true, abcShareA: 80, abcShareB: 15, intervalA: 30, intervalB: 90, intervalC: 365,
  dailyLines: { s1: 40 }, trackUnitCondition: true, refurbishedRate: 80, usedRate: 50, shipmentNumberPrefix: 'TR-',
};
const stores = [{ id: 's1', code: 'MAIN', name: 'Main store' }, { id: 's2', code: 'SITE2', name: 'Second site' }];
const keepUp = [{ storeId: 's1', code: 'MAIN', levelsA: 10, levelsB: 40, levelsC: 200, keepUp: 12 }, { storeId: 's2', code: 'SITE2', levelsA: 1, levelsB: 2, levelsC: 3, keepUp: 7 }];
const view = (editable: boolean, errors: Record<string, string> = {}) => withoutStyles(renderHtml(
  <InventorySettingsView draft={draft} stores={stores} keepUp={keepUp} editable={editable} errors={errors} busy={false} onChange={() => {}} onSave={() => {}} />));

describe('InventorySettings', () => {
  it("shows each store's keep-up number", () => {
    const html = view(true);
    expect(html).toContain('MAIN');
    expect(html).toContain('keeps up at 12');
    expect(html).toContain('SITE2');
    expect(html).toContain('keeps up at 7');
  });

  it('is read-only without settings.manage', () => {
    const html = view(false);
    const inputs = html.match(/<input[^>]*>/g) ?? [];
    expect(inputs.length).toBeGreaterThan(8);
    expect(inputs.filter((i) => !/disabled/.test(i))).toEqual([]);
    expect(html).not.toContain('>Save<');
    expect(view(true)).toContain('>Save<');
  });

  it("shows the server's message beside the field it is about", () => {
    expect(view(true, { 'settings.inventory.intervals': 'Count intervals are 1 to 730 days.' })).toContain('Count intervals are 1 to 730 days.');
  });

  it('has its words in both languages', () => {
    for (const l of [en, ar] as unknown as { invSettings: Record<string, string> }[]) expect(Object.keys(l.invSettings).length).toBeGreaterThan(10);
  });
});
