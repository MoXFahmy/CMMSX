import { describe, expect, it } from 'vitest';
import type { CustomField } from '@/api/types';
import type { AiStatus } from '@/components/aiStatus';
import { formatRating, isOutside, printedAssetFields, rangeText, readButton } from './specs';

describe('formatRating', () => {
  it('shows a single value with its unit', () => {
    expect(formatRating('14.9', 'kW')).toBe('14.9 kW');
    expect(formatRating('15', 'kW')).toBe('15 kW');
  });

  it('shows a pair (or a triple) as written, slash and all', () => {
    expect(formatRating('400/690', 'V')).toBe('400/690 V');
    expect(formatRating('220/380/415', 'V')).toBe('220/380/415 V');
    expect(formatRating(' 400 / 690 ', 'V')).toBe('400/690 V');
  });

  it('shows a range with a dash, whichever way it was typed', () => {
    expect(formatRating('380..415', 'V')).toBe('380–415 V');
    expect(formatRating('380-415', 'V')).toBe('380–415 V');
    expect(formatRating('380 to 415', 'V')).toBe('380–415 V');
    expect(formatRating('415..380', 'V')).toBe('380–415 V');
  });

  it('keeps a minus sign on a value and on either end of a range', () => {
    expect(formatRating('-20', '°C')).toBe('-20 °C');
    expect(formatRating('-20..40', '°C')).toBe('-20–40 °C');
    expect(formatRating('−20', '°C')).toBe('-20 °C');
  });

  it('shows the bare value when there is no unit', () => {
    expect(formatRating('380..415', null)).toBe('380–415');
    expect(formatRating('400/690', '')).toBe('400/690');
    expect(formatRating('15', undefined)).toBe('15');
  });

  it('drops trailing zeros as the server stores them', () => {
    expect(formatRating('15.0', 'kW')).toBe('15 kW');
    expect(formatRating('14.90', 'kW')).toBe('14.9 kW');
  });

  it('leaves anything that is not a rating as it is, without a unit', () => {
    expect(formatRating('about 15', 'kW')).toBe('about 15');
    expect(formatRating('', 'kW')).toBe('');
    expect(formatRating(null, 'kW')).toBe('');
  });
});

describe('isOutside', () => {
  it('marks a single value below the least or above the most', () => {
    expect(isOutside('0.2', 0.37, 315)).toBe(true);
    expect(isOutside('400', 0.37, 315)).toBe(true);
    expect(isOutside('15', 0.37, 315)).toBe(false);
    expect(isOutside('315', 0.37, 315)).toBe(false);
  });

  it('marks a pair when any of its values is outside', () => {
    expect(isOutside('400/690', 0, 500)).toBe(true);
    expect(isOutside('100/400', 200, 1000)).toBe(true);
    expect(isOutside('400/450', 0, 500)).toBe(false);
  });

  it('marks a range when either end is outside', () => {
    expect(isOutside('380..415', null, 400)).toBe(true);
    expect(isOutside('380..415', 390, null)).toBe(true);
    expect(isOutside('380..415', 300, 500)).toBe(false);
  });

  it('treats a missing limit as open, and never marks what is not a rating', () => {
    expect(isOutside('99999', null, null)).toBe(false);
    expect(isOutside('-40', undefined, 100)).toBe(false);
    expect(isOutside('about 15', 0, 10)).toBe(false);
    expect(isOutside('', 0, 10)).toBe(false);
    expect(isOutside(null, 0, 10)).toBe(false);
  });
});

describe('rangeText', () => {
  it('words the usual range with its unit', () => {
    expect(rangeText(0.37, 315, 'kW')).toBe('0.37–315 kW');
    expect(rangeText(null, 500, 'V')).toBe('≤ 500 V');
    expect(rangeText(10, null, null)).toBe('≥ 10');
    expect(rangeText(null, null, 'kW')).toBeNull();
  });
});

describe('readButton', () => {
  const status = (over: Partial<AiStatus> = {}, readings: Partial<AiStatus['readings']> = {}): AiStatus => ({
    configured: true, enabled: true, ceiling: 300, limit: 300, used: 0, renewsOn: '2027-01-01',
    readings: { available: true, ceiling: 2000, limit: 2000, used: 5, renewsOn: '2027-01-01', ...readings },
    manuals: { available: true, ceiling: 20, limit: 20, used: 0, renewsOn: '2027-01-01' }, ...over,
  });

  it('shows the button to people who may record, while readings are on', () => {
    expect(readButton(status(), true)).toBe('ready');
  });

  it('hides it from people who may not record nameplates', () => {
    expect(readButton(status(), false)).toBe('hidden');
  });

  it('hides it when AI is off or not set up, or readings are set to 0', () => {
    expect(readButton(status({ enabled: false }), true)).toBe('hidden');
    expect(readButton(status({ configured: false }), true)).toBe('hidden');
    expect(readButton(status({}, { limit: 0, available: false }), true)).toBe('hidden');
    expect(readButton(undefined, true)).toBe('hidden');
  });

  it('shows it used up (disabled) when the month is used', () => {
    expect(readButton(status({}, { limit: 20, used: 20, available: false }), true)).toBe('usedUp');
    expect(readButton(status({}, { limit: 20, used: 25, available: false }), true)).toBe('usedUp');
    expect(readButton(status({}, { limit: 20, used: 19 }), true)).toBe('ready');
  });
});

describe('printedAssetFields', () => {
  const field = (over: Partial<CustomField>): CustomField => ({
    id: over.key ?? 'f', entityType: 'Asset', key: 'f', label: 'F', dataType: 'Text', options: [], isRequired: false, sortOrder: 1,
    categoryIds: [], showInList: false, ...over,
  });

  it('prints specification numbers with their unit, and other fields as stored', () => {
    const defs = [
      field({ key: 'voltage_v', label: 'Voltage', dataType: 'Number', isSpecification: true, unit: 'V' }),
      field({ key: 'range_v', label: 'Range', dataType: 'Number', isSpecification: true, unit: 'V' }),
      field({ key: 'qty', label: 'Quantity', dataType: 'Number', unit: 'pcs' }),
      field({ key: 'ip', label: 'IP rating', dataType: 'Text', isSpecification: true }),
      field({ key: 'none', label: 'Empty', dataType: 'Number', isSpecification: true, unit: 'kW' }),
    ];
    const printed = printedAssetFields(defs, { voltage_v: '400/690', range_v: '380..415', qty: '3', ip: 'IP55' });
    expect(printed).toEqual([
      { key: 'voltage_v', label: 'Voltage', value: '400/690 V' },
      { key: 'range_v', label: 'Range', value: '380–415 V' },
      { key: 'qty', label: 'Quantity', value: '3' },
      { key: 'ip', label: 'IP rating', value: 'IP55' },
      { key: 'none', label: 'Empty', value: null },
    ]);
  });

  it('prints nothing for every field when the asset has no values yet', () => {
    expect(printedAssetFields([field({ key: 'a', label: 'A' })], undefined)).toEqual([{ key: 'a', label: 'A', value: null }]);
  });
});
