import { describe, expect, it } from 'vitest';
import { DEFAULT_DRAFT, SERVICE_LEVEL_CHOICES, canSave, seedDraft, toPayload, validate, type StockDraft, type StockSettingsDoc } from './stockSettings';

const draft = (over: Partial<StockDraft> = {}): StockDraft => ({ ...DEFAULT_DRAFT, serviceLevels: { ...DEFAULT_DRAFT.serviceLevels }, ...over });

describe('stock settings: the defaults and choices', () => {
  it('has the spec defaults and the six service-level choices', () => {
    expect(SERVICE_LEVEL_CHOICES).toEqual([90, 95, 97.5, 98, 99, 99.5]);
    expect(DEFAULT_DRAFT.serviceLevels).toEqual({ Low: 90, Medium: 95, High: 97.5, Critical: 99 });
    expect(validate(DEFAULT_DRAFT)).toEqual({});
  });
});

describe('stock settings: validate', () => {
  it('keeps slow-moving days at most the history length (months x 30)', () => {
    expect(validate(draft({ historyMonths: 6, slowMovingDays: 180 }))).toEqual({});
    expect(validate(draft({ historyMonths: 6, slowMovingDays: 181 })).slowMovingDays).toEqual({ key: 'errSlowHistory', values: { days: 180 } });
    expect(validate(draft({ historyMonths: 12, slowMovingDays: 360 }))).toEqual({});
  });
  it('keeps slow-moving days between 30 and 730', () => {
    expect(validate(draft({ slowMovingDays: 29 })).slowMovingDays?.key).toBe('errSlow');
    expect(validate(draft({ historyMonths: 36, slowMovingDays: 731 })).slowMovingDays?.key).toBe('errSlow');
    expect(validate(draft({ historyMonths: 36, slowMovingDays: 730, obsoleteDays: 731 }))).toEqual({});
  });
  it('wants obsolete days above the slow-moving days, up to 1,825', () => {
    expect(validate(draft({ slowMovingDays: 180, obsoleteDays: 180 })).obsoleteDays?.key).toBe('errObsolete');
    expect(validate(draft({ slowMovingDays: 180, obsoleteDays: 181 }))).toEqual({});
    expect(validate(draft({ obsoleteDays: 1825 }))).toEqual({});
    expect(validate(draft({ obsoleteDays: 1826 })).obsoleteDays?.key).toBe('errObsolete');
    expect(validate(draft({ obsoleteDays: '' })).obsoleteDays?.key).toBe('errObsolete');
  });
  it('takes only the six service levels for every class', () => {
    expect(validate(draft({ serviceLevels: { Low: 90, Medium: 95, High: 96, Critical: 99 } })).serviceLevels?.key).toBe('errServiceLevel');
    expect(validate(draft({ serviceLevels: { Low: 98, Medium: 99.5, High: 99, Critical: 99.5 } }))).toEqual({});
  });
  it('checks the ranges of the other fields', () => {
    expect(validate(draft({ historyMonths: 5 })).historyMonths).toBeDefined();
    expect(validate(draft({ historyMonths: 37 })).historyMonths).toBeDefined();
    expect(validate(draft({ defaultLeadTimeDays: 0 })).defaultLeadTimeDays).toBeDefined();
    expect(validate(draft({ defaultLeadTimeDays: 366 })).defaultLeadTimeDays).toBeDefined();
    expect(validate(draft({ orderCoverDays: 6 })).orderCoverDays).toBeDefined();
    expect(validate(draft({ orderCoverDays: 365 }))).toEqual({});
    expect(validate(draft({ holdingRatePercent: 0 })).holdingRatePercent).toBeDefined();
    expect(validate(draft({ holdingRatePercent: 101 })).holdingRatePercent).toBeDefined();
    expect(validate(draft({ criticalSpareMinimum: 0 })).criticalSpareMinimum).toBeDefined();
    expect(validate(draft({ criticalSpareMinimum: 101 })).criticalSpareMinimum).toBeDefined();
    expect(validate(draft({ historyMonths: 12.5 })).historyMonths).toBeDefined();
  });
  it('leaves the ordering cost blank (off) or 0 or more', () => {
    expect(validate(draft({ orderingCost: '' }))).toEqual({});
    expect(validate(draft({ orderingCost: 0 }))).toEqual({});
    expect(validate(draft({ orderingCost: 25.5 }))).toEqual({});
    expect(validate(draft({ orderingCost: -1 })).orderingCost?.key).toBe('errCost');
  });
});

describe('stock settings: canSave and seeding', () => {
  it('saves only once seeded and not while busy', () => {
    expect(canSave(false, null)).toBe(false);
    expect(canSave(true, null)).toBe(true);
    expect(canSave(true, 'save')).toBe(false);
    expect(canSave(true, 'run')).toBe(false);
  });
  const doc: StockSettingsDoc = { ...toPayload(DEFAULT_DRAFT), orderingCost: 40, needsApproval: false, serviceLevels: { Low: 90, Medium: 95, High: 98, Critical: 99.5 } };
  it('seeds once from the server, with copies, and never again', () => {
    const first = seedDraft(false, doc)!;
    expect(first.orderingCost).toBe(40);
    expect(first.needsApproval).toBe(false);
    expect(first.serviceLevels).toEqual(doc.serviceLevels);
    expect(first.serviceLevels).not.toBe(doc.serviceLevels);
    expect(seedDraft(true, doc)).toBeNull();
    expect(seedDraft(false, undefined)).toBeNull();
  });
  it('shows a blank ordering cost for null, and sends it back as null', () => {
    const first = seedDraft(false, { ...doc, orderingCost: null })!;
    expect(first.orderingCost).toBe('');
    expect(toPayload(first).orderingCost).toBeNull();
    expect(toPayload({ ...first, orderingCost: 12 }).orderingCost).toBe(12);
  });
  it('sends the whole object', () => {
    expect(Object.keys(toPayload(DEFAULT_DRAFT)).sort()).toEqual(['criticalSpareMinimum', 'defaultLeadTimeDays', 'historyMonths', 'holdingRatePercent', 'needsApproval', 'obsoleteDays',
      'orderCoverDays', 'orderingCost', 'serviceLevels', 'slowMovingDays', 'unlinkedClass']);
  });
});
