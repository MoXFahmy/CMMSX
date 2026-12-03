import type { AssetDetail, CustomField, CustomFieldType } from '@/api/types';
import { pick } from '@/components/bilingual';

/** Compare takes two to six assets of one category (0.32.0). */
export const COMPARE_MIN = 2;
export const COMPARE_MAX = 6;

/**
 * One line of the Compare table. `key` is "brand", "model", "serial", "also" or a specification's key; the built-in lines have no label
 * here (the page words them). `values` are the stored forms ("400/690"), one per asset in the order given. `rating` marks a Number
 * specification, shown with its unit.
 */
export type CompareRow = {
  key: string; label: string; unit?: string | null; values: (string | null)[]; differs: boolean;
  type?: CustomFieldType; rating?: boolean;
};

/** Why a selection can't be compared; the Compare button says so. */
export type CompareIssue = 'few' | 'many' | 'mixed';

/** Whether the ticked assets can be compared: two to six, all of one category. */
export function canCompare(assets: { categoryId?: string | null }[]): { ok: true } | { ok: false; reason: CompareIssue } {
  if (assets.length > COMPARE_MAX) return { ok: false, reason: 'many' };
  if (assets.length < COMPARE_MIN) return { ok: false, reason: 'few' };
  const first = assets[0].categoryId;
  return first && assets.every((a) => a.categoryId === first) ? { ok: true } : { ok: false, reason: 'mixed' };
}

const clean = (v?: string | null): string | null => { const s = (v ?? '').trim(); return s === '' ? null : s; };

function row(key: string, label: string, values: (string | null)[], extra: Partial<CompareRow> = {}): CompareRow {
  return { key, label, values, differs: values.some((v) => v !== values[0]), ...extra };
}

/**
 * The lines of the Compare table: brand, model, serial number, each specification of the assets' category, then "Also on the plate".
 * Values compare by their stored form: "400/690" equals "400/690" and empty equals empty. Assumes the assets share a category (see
 * {@link canCompare}); a specification counts when it is for every category or for that one.
 */
export function compareRows(assets: AssetDetail[], fields: CustomField[]): CompareRow[] {
  const category = assets[0]?.categoryId;
  const specs = fields.filter((f) => f.isSpecification && (f.categoryIds.length === 0 || (!!category && f.categoryIds.includes(category))));
  return [
    row('brand', 'brand', assets.map((a) => clean(a.manufacturer))),
    row('model', 'model', assets.map((a) => clean(a.model))),
    row('serial', 'serial', assets.map((a) => clean(a.serialNumber))),
    ...specs.map((f) => row(f.key, pick(f.label, f.labelAr), assets.map((a) => clean(a.customFields?.[f.key])),
      { unit: f.unit, type: f.dataType, rating: f.dataType === 'Number' })),
    row('also', 'also', assets.map((a) => clean(a.nameplateText))),
  ];
}
