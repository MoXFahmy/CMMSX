import { describe, expect, it } from 'vitest';
import fs from 'node:fs';
import path from 'node:path';
import i18next from 'i18next';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { rankCodes, reasonKey, type CodeHistoryTiers, type CodeKind, type CodeSuggestion } from './codeSuggest';

type Case = {
  name: string;
  history: CodeHistoryTiers;
  kind: CodeKind;
  symptomId: string | null;
  causeId: string | null;
  inactive: string[];
  expect: CodeSuggestion[];
};

// The cases are shared with the C# rule (CodeSuggestRuleTests); vitest runs with cwd = web/.
const cases: Case[] = JSON.parse(
  fs.readFileSync(path.resolve(process.cwd(), '../server/FourC.Cmms.Tests/Data/code-suggest-cases.json'), 'utf8'),
);

describe('code suggestion rule (shared cases)', () => {
  it('has the shared cases', () => expect(cases.length).toBeGreaterThanOrEqual(15));

  it.each(cases.map((c) => [c.name, c] as const))('%s', (_name, c) => {
    expect(rankCodes(c.history, c.kind, c.symptomId, c.causeId, new Set(c.inactive))).toEqual(c.expect);
  });

  it('reasonKey picks the tier\'s key', () => {
    const base = { codeId: 'x', confidence: 'Low' as const, count: 2, of: 7 };
    expect(reasonKey({ ...base, tier: 'Asset' })).toEqual({ key: 'codes.reason.asset', values: { count: 2, of: 7 } });
    expect(reasonKey({ ...base, tier: 'Model' }).key).toBe('codes.reason.model');
    expect(reasonKey({ ...base, tier: 'Category' }).key).toBe('codes.reason.category');
    expect(reasonKey({ ...base, tier: 'Organization' }).key).toBe('codes.reason.organization');
  });

  it('the reason texts resolve with {{count}} (plain keys, no plural suffix needed)', async () => {
    const i = i18next.createInstance();
    await i.init({ lng: 'en', resources: { en: { translation: en }, ar: { translation: ar } }, interpolation: { escapeValue: false } });
    const s: CodeSuggestion = { codeId: 'x', confidence: 'High', tier: 'Asset', count: 3, of: 5 };
    const { key, values } = reasonKey(s);
    expect(i.t(key, values)).toBe('3 of the last 5 jobs on this asset');
    expect(i.t(key, { ...values, lng: 'ar' })).toBe('3 من آخر 5 أعمال على هذا الأصل');
  });
});
