import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { KitMoveFields, KitPanelView, kitTotal, type KitInfo } from './KitPanel';

const kit: KitInfo = {
  isKit: true,
  components: [
    { partId: 'p1', partNumber: 'BOLT-8', name: 'Bolt M8', unit: 'pc', quantityPerKit: 4, averageCost: 0.5 },
    { partId: 'p2', partNumber: 'SEAL-1', name: 'Seal ring', unit: 'pc', quantityPerKit: 1, averageCost: 12 },
  ],
  usedIn: [{ kitPartId: 'k9', partNumber: 'OVERHAUL', name: 'Overhaul kit' }],
  history: [{ reference: 'KIT-0001', date: '2026-12-02', storeCode: 'MAIN', kind: 'assemble', kits: 3, kitUnitCost: 14 }],
};
const view = (over: { canTransact?: boolean; canManage?: boolean; info?: KitInfo } = {}) => withoutStyles(renderHtml(
  <KitPanelView kit={over.info ?? kit} unit="pc" currency="USD" canTransact={over.canTransact ?? false} canManage={over.canManage ?? false}
    onEdit={() => {}} onAssemble={() => {}} onBreak={() => {}} />));

describe('kitTotal', () => {
  it('sums quantity times cost', () => {
    expect(kitTotal([{ quantityPerKit: 4, averageCost: 0.5 }, { quantityPerKit: 1, averageCost: 12 }])).toBe(14);
    expect(kitTotal([])).toBe(0);
  });
});

describe('KitPanel', () => {
  it('hides Assemble without inventory.transact', () => {
    const without = view();
    expect(without).not.toContain('>Assemble<');
    expect(without).not.toContain('Break apart');
    const withIt = view({ canTransact: true });
    expect(withIt).toContain('>Assemble<');
    expect(withIt).toContain('Break apart');
  });

  it('hides editing without inventory.manage', () => {
    expect(view()).not.toContain('Edit kit');
    expect(view({ canManage: true })).toContain('Edit kit');
  });

  it('shows the parts, the cost of one kit, where the part is used and the assemblies', () => {
    const html = view();
    for (const w of ['BOLT-8', 'Bolt M8', 'SEAL-1', 'OVERHAUL', 'KIT-0001', 'Assembled']) expect(html).toContain(w);
    expect(html).toContain('Cost of one kit');
    expect(html).toContain('$14.00');
  });

  it('offers to make a part a kit only to those who manage inventory', () => {
    const none: KitInfo = { isKit: false, components: [], usedIn: [], history: [] };
    expect(view({ info: none })).not.toContain('Make this a kit');
    expect(view({ info: none, canManage: true })).toContain('Make this a kit');
  });
});

describe('KitMoveFields', () => {
  it('asks for the store, how many kits and the date', () => {
    const html = withoutStyles(renderHtml(<KitMoveFields stores={[{ id: 's1', code: 'MAIN', name: 'Main' }]} storeId="s1" kits={2} date={new Date('2026-12-02')}
      onStore={() => {}} onKits={() => {}} onDate={() => {}} />));
    for (const w of ['Store', 'How many kits', 'Date']) expect(html).toContain(w);
  });
});
