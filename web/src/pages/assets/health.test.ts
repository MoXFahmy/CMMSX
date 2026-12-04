import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { CONTRIBUTOR_KEYS, bulkBody, bulkReady, bandTone, barPercent, factsText, parseOptionalNumber, riskTone, sortContributors, trendPoints, type ContributorKey } from './health';

describe('health tones (0.37.0)', () => {
  it('colours every health band', () => {
    expect(bandTone('good')).toBe('green');
    expect(bandTone('fair')).toBe('lime');
    expect(bandTone('poor')).toBe('yellow');
    expect(bandTone('veryPoor')).toBe('orange');
    expect(bandTone('failing')).toBe('red');
  });
  it('colours every risk band', () => {
    expect(riskTone('low')).toBe('green');
    expect(riskTone('medium')).toBe('yellow');
    expect(riskTone('high')).toBe('orange');
    expect(riskTone('veryHigh')).toBe('red');
  });
  it('has no colour for no band', () => {
    expect(bandTone(null)).toBe('gray');
    expect(riskTone(undefined)).toBe('gray');
  });
  it('lists the contributors in the spec order', () => {
    expect(CONTRIBUTOR_KEYS).toEqual(['age', 'pm', 'breakdowns', 'readings', 'backlog', 'downtime', 'cost', 'steps']);
  });
});

describe('facts in words (0.37.0)', () => {
  const en = i18n.getFixedT('en');
  const ar = i18n.getFixedT('ar');
  const cases: { key: ContributorKey; facts: Record<string, unknown> | null; en: string; ar: string }[] = [
    { key: 'age', facts: { effectiveAge: 6.4, expectedLife: 10 }, en: '6.4 years old, expected life 10 years', ar: 'العمر 6.4 سنة، العمر المتوقع 10 سنة' },
    { key: 'age', facts: { effectiveAge: 6.4, expectedLife: null }, en: '6.4 years old, no expected life set', ar: 'العمر 6.4 سنة، دون عمر متوقع محدد' },
    { key: 'age', facts: { effectiveAge: null, expectedLife: 10 }, en: 'No install date', ar: 'لا يوجد تاريخ تركيب' },
    { key: 'pm', facts: { counted: 8, onTime: 6, overdue: 1 }, en: '6 of 8 on time, 1 overdue', ar: '6 من 8 في موعدها، 1 متأخرة' },
    { key: 'pm', facts: { counted: 0, onTime: 0, overdue: 0 }, en: 'No PM work due in 12 months', ar: 'لا صيانة وقائية مستحقة خلال 12 شهرًا' },
    { key: 'breakdowns', facts: { n: 4, last: 3, prev: 1 }, en: '4 breakdowns in 12 months, rising', ar: '4 أعطال خلال 12 شهرًا، في ازدياد' },
    { key: 'breakdowns', facts: { n: 1, last: 0, prev: 1 }, en: '1 breakdown in 12 months, falling', ar: 'عطل واحد خلال 12 شهرًا، في انخفاض' },
    { key: 'breakdowns', facts: { n: 2, last: 1, prev: 1 }, en: '2 breakdowns in 12 months, steady', ar: 'عطلان خلال 12 شهرًا، ثابتة' },
    { key: 'breakdowns', facts: { n: 0, last: 0, prev: 0 }, en: 'No breakdowns in 12 months', ar: 'لا أعطال خلال 12 شهرًا' },
    { key: 'readings', facts: { points: 20, alarms: 2, alerts: 3 }, en: '20 readings, 2 alarms, 3 alerts', ar: '20 قراءة، 2 إنذارات، 3 تنبيهات' },
    { key: 'readings', facts: { points: 0, alarms: 0, alerts: 0 }, en: 'No readings in 12 months', ar: 'لا قراءات خلال 12 شهرًا' },
    { key: 'backlog', facts: { open: 5, old: 2 }, en: '5 open, 2 older than 30 days', ar: '5 مفتوحة، 2 أقدم من 30 يومًا' },
    { key: 'backlog', facts: { open: 0, old: 0 }, en: 'No open work', ar: 'لا أعمال مفتوحة' },
    { key: 'downtime', facts: { planned: 2000, down: 36.5 }, en: 'Down 36.5 of 2000 planned hours', ar: 'توقف 36.5 من 2000 ساعة تشغيل مخططة' },
    { key: 'downtime', facts: { planned: 0, down: 0 }, en: 'No planned running hours', ar: 'لا ساعات تشغيل مخططة' },
    { key: 'cost', facts: { ratio: 1.25 }, en: 'Cost is 125% of the year before', ar: 'التكلفة 125% من السنة السابقة' },
    { key: 'cost', facts: { ratio: null }, en: 'No cost the year before to compare', ar: 'لا تكلفة في السنة السابقة للمقارنة' },
    { key: 'steps', facts: { ok: 40, notOk: 10 }, en: '10 of 50 checklist steps not OK', ar: '10 من 50 خطوة غير مطابقة' },
    { key: 'steps', facts: { ok: 0, notOk: 0 }, en: 'No checklist steps recorded', ar: 'لا خطوات قوائم فحص مسجلة' },
    { key: 'steps', facts: null, en: 'No checklist steps recorded', ar: 'لا خطوات قوائم فحص مسجلة' },
  ];
  it.each(cases)('says $key in English and Arabic ($en)', (c) => {
    expect(factsText(c.key, c.facts, en)).toBe(c.en);
    expect(factsText(c.key, c.facts, ar)).toBe(c.ar);
  });
  it('covers all eight keys', () => {
    expect(new Set(cases.map((c) => c.key))).toEqual(new Set(CONTRIBUTOR_KEYS));
  });
});

const c = (key: string, pointsLost: number) => ({ key, score: 50, weight: 1, pointsLost, facts: {} });

describe('contributor order and bars (0.37.0)', () => {
  it('sorts by points lost, largest first, with ties in the spec order', () => {
    const shuffled = [c('backlog', 0.5), c('steps', 0), c('cost', 0.9), c('pm', 1.2), c('downtime', 0), c('age', 4.1), c('breakdowns', 6.5), c('readings', 0)];
    expect(sortContributors(shuffled).map((r) => r.key)).toEqual(['breakdowns', 'age', 'pm', 'cost', 'backlog', 'readings', 'downtime', 'steps']);
  });
  it('does not change its input', () => {
    const input = [c('cost', 1), c('age', 2)];
    sortContributors(input);
    expect(input.map((r) => r.key)).toEqual(['cost', 'age']);
  });
  it('sizes a bar against the largest loss', () => {
    expect(barPercent(3, 6)).toBe(50);
    expect(barPercent(6, 6)).toBe(100);
    expect(barPercent(0, 0)).toBe(0);
  });
});

describe('trend points (0.37.0)', () => {
  it('keeps nulls as gaps and says a line needs two scored days', () => {
    const r = trendPoints([{ day: '2026-12-01', health: null}, { day: '2026-12-02', health: 50 }, { day: '2026-12-03', health: null}]);
    expect(r.rows.map((x) => x.health)).toEqual([null, 50, null]);
    expect(r.hasLine).toBe(false);
  });
  it('has a line with two scored days', () => {
    expect(trendPoints([{ day: '2026-12-01', health: 50 }, { day: '2026-12-02', health: 55 }]).hasLine).toBe(true);
  });
  it('has no line for no days', () => {
    expect(trendPoints([])).toEqual({ rows: [], hasLine: false });
  });
});

describe('optional numbers (0.37.0)', () => {
  it('reads empty as none, numbers as numbers and anything else as invalid', () => {
    expect(parseOptionalNumber('')).toBeNull();
    expect(parseOptionalNumber(12.5)).toBe(12.5);
    expect(parseOptionalNumber('3')).toBe(3);
    expect(parseOptionalNumber('-')).toBeUndefined();
    expect(parseOptionalNumber(NaN)).toBeUndefined();
  });
});

describe('bulk assessment (0.37.0)', () => {
  const none = { safety: null, production: null, cost: null, environment: null, likelihood: null };
  it('needs the likelihood and at least one consequence', () => {
    expect(bulkReady(none)).toBe(false);
    expect(bulkReady({ ...none, likelihood: '3' })).toBe(false);
    expect(bulkReady({ ...none, safety: '4' })).toBe(false);
    expect(bulkReady({ ...none, environment: '2', likelihood: '3' })).toBe(true);
  });
  it('sends the ids and the ratings as numbers, with null for not rated', () => {
    expect(bulkBody(['a', 'b'], { safety: '4', production: null, cost: '2', environment: null, likelihood: '3' }))
      .toEqual({ ids: ['a', 'b'], safety: 4, production: null, cost: 2, environment: null, likelihood: 3 });
  });
});
