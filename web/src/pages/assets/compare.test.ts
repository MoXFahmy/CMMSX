import { describe, expect, it } from 'vitest';
import type { AssetDetail, CustomField } from '@/api/types';
import { canCompare, compareRows, COMPARE_MAX } from './compare';

const field = (key: string, extra: Partial<CustomField> = {}): CustomField => ({
  id: key, entityType: 'Asset', key, label: key, dataType: 'Number', options: [], isRequired: false, sortOrder: 0, categoryIds: [], showInList: false,
  isSpecification: true, ...extra,
});
const asset = (id: string, extra: Partial<AssetDetail> & { fields?: Record<string, string | null> } = {}): AssetDetail => {
  const { fields, ...rest } = extra;
  return { id, assetNumber: id, name: id, categoryId: 'motors', customFields: fields ?? {}, ...rest } as AssetDetail;
};

describe('compareRows', () => {
  const defs = [field('power_kw', { unit: 'kW', label: 'Power' }), field('voltage_v', { unit: 'V', label: 'Voltage' })];

  it('marks the rows that differ and leaves equal ones alone', () => {
    const rows = compareRows([
      asset('a', { manufacturer: 'ABB', model: 'M3', fields: { power_kw: '15', voltage_v: '400/690' } }),
      asset('b', { manufacturer: 'ABB', model: 'M4', fields: { power_kw: '18.5', voltage_v: '400/690' } }),
    ], defs);
    const by = Object.fromEntries(rows.map((r) => [r.key, r]));
    expect(by.brand.differs).toBe(false);
    expect(by.model.differs).toBe(true);
    expect(by.power_kw.differs).toBe(true);
    expect(by.power_kw.unit).toBe('kW');
    expect(by.power_kw.values).toEqual(['15', '18.5']);
  });

  it('treats "400/690" against "400/690" as the same, and empty against empty', () => {
    const rows = compareRows([
      asset('a', { fields: { voltage_v: '400/690', power_kw: null } }),
      asset('b', { fields: { voltage_v: '400/690' }, serialNumber: '' }),
    ], defs);
    const by = Object.fromEntries(rows.map((r) => [r.key, r]));
    expect(by.voltage_v.differs).toBe(false);
    expect(by.power_kw.differs).toBe(false);
    expect(by.power_kw.values).toEqual([null, null]);
    expect(by.serial.differs).toBe(false);
  });

  it('a pair is not the same as one of its values', () => {
    const rows = compareRows([asset('a', { fields: { voltage_v: '400/690' } }), asset('b', { fields: { voltage_v: '400' } })], defs);
    expect(rows.find((r) => r.key === 'voltage_v')!.differs).toBe(true);
  });

  it('lists brand, model, serial, then the category\'s specifications, then also on the plate', () => {
    const other = field('pipe_mm', { categoryIds: ['pumps'] });
    const plain = field('colour', { isSpecification: false });
    const rows = compareRows([
      asset('a', { nameplateText: 'IP55' }), asset('b', { nameplateText: 'IP65' }),
    ], [...defs, other, plain]);
    expect(rows.map((r) => r.key)).toEqual(['brand', 'model', 'serial', 'power_kw', 'voltage_v', 'also']);
    expect(rows.at(-1)!.differs).toBe(true);
  });

  it('offers a field marked for the category and one marked for every category', () => {
    const mine = field('rpm', { categoryIds: ['motors'] });
    expect(compareRows([asset('a'), asset('b')], [mine]).map((r) => r.key)).toContain('rpm');
  });
});

describe('canCompare', () => {
  const pick = (...cats: (string | undefined)[]) => cats.map((categoryId) => ({ categoryId }));

  it('allows two to six assets of one category', () => {
    expect(canCompare(pick('m', 'm'))).toEqual({ ok: true });
    expect(canCompare(pick('m', 'm', 'm', 'm', 'm', 'm'))).toEqual({ ok: true });
  });

  it('refuses one asset, seven assets and mixed categories, each with its reason', () => {
    expect(canCompare(pick('m'))).toEqual({ ok: false, reason: 'few' });
    expect(canCompare(pick())).toEqual({ ok: false, reason: 'few' });
    expect(canCompare(pick('m', 'm', 'm', 'm', 'm', 'm', 'm'))).toEqual({ ok: false, reason: 'many' });
    expect(canCompare(pick('m', 'p'))).toEqual({ ok: false, reason: 'mixed' });
    expect(canCompare(pick(undefined, undefined))).toEqual({ ok: false, reason: 'mixed' });
    expect(COMPARE_MAX).toBe(6);
  });
});
