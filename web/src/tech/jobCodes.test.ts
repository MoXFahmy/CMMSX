import { describe, expect, it } from 'vitest';
import fs from 'node:fs';
import path from 'node:path';
import i18next, { type TFunction } from 'i18next';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import type { RequiredCodes } from '@/api/types';
import { codeOptions } from '@/components/codes';
import { rankCodes, type HistoryRow } from '@/components/codeSuggest';
import { causeOptions, jobHistory, jobLastJobs, jobSuggestions, missingCodes, symptomChange } from './jobCodes';
import type { TechBundle, TechJob } from './types';

const row = (symptomId: string | null, causeId: string | null, remedyId: string | null, count: number, lastUsed = '2026-11-01T00:00:00Z'): HistoryRow =>
  ({ symptomId, causeId, remedyId, count, lastUsed });

const job = (over: Partial<TechJob> = {}): TechJob => ({
  id: 'j1', number: 'WO-1', title: 'Job', type: 'Corrective', priority: 'High', status: 'InProgress', siteId: 'site',
  roundAssets: [], tasks: [], plannedParts: [], files: [], comments: [], myLabor: [], ...over,
});

const model = 'cat|grundfos|cr5';
const history: NonNullable<TechBundle['codeHistory']> = {
  // Two jobs on the asset: too few, so the model's history counts.
  assets: { a1: [row('s1', 'c1', null, 2)] },
  models: { [model]: [row('s1', 'c1', 'r1', 3), row('s2', 'c2', 'r1', 4), row('s1', 'c3', null, 1)], other: [row('s2', 'c1', null, 9)] },
  categories: { cat: [row('s1', 'c1', null, 9)], fans: [row('s2', 'c2', null, 9)] },
  organization: [row('s2', 'c2', 'r1', 20)],
  lastJobs: { a1: [{ id: 'w9', number: 'WO-9', title: 'Seal', completedAt: '2026-11-01T00:00:00Z', symptom: null, cause: null, remedy: null }] },
};

const bundle = (over: Partial<TechBundle> = {}): TechBundle => ({
  employeeId: 'e', userId: 'u', jobs: [],
  symptoms: [{ id: 's1', code: 'S1', name: 'Leak' }, { id: 's2', code: 'S2', name: 'Noise' }],
  // c3 is in the history but not on the phone's list (made inactive or deleted since).
  failureCodes: [{ id: 'c1', code: 'C1', name: 'Bearing' }, { id: 'c2', code: 'C2', name: 'Seal' }],
  remedies: [{ id: 'r1', code: 'R1', name: 'Replace' }],
  codePairs: { symptomCause: [{ first: 's1', second: 'c1', count: 5 }, { first: 's2', second: 'c2', count: 7 }], causeRemedy: [] },
  completionRules: { notes: false, labour: false, allSteps: false, failureCodeOnBreakdown: false },
  codeHistory: history, ...over,
});

const keyed = job({ symptomId: 's1', historyKey: { assetId: 'a1', modelKey: model, categoryId: 'cat' } });
const plain = ((k: string) => k) as unknown as TFunction;

describe('codes on the phone (0.31.0)', () => {
  it('cause options follow the picked symptom', () => {
    const b = bundle();
    // The job came with S1; the technician picked S2: the causes most often found with S2 come first.
    expect(causeOptions(b, 's2', plain)).toEqual(codeOptions(b.failureCodes, b.codePairs!.symptomCause, 's2', plain));
    expect(causeOptions(b, 's2', plain)[0]).toEqual({ group: 'codes.mostUsed', items: [{ value: 'c2', label: 'C2 · Seal' }] });
    expect(causeOptions(b, null, plain)).toEqual([{ value: 'c1', label: 'C1 · Bearing' }, { value: 'c2', label: 'C2 · Seal' }]);
  });

  it('chips equal rankCodes on the bundle', () => {
    const b = bundle();
    const tiers = { asset: history.assets.a1, model: history.models[model], category: history.categories.cat, organization: history.organization };
    expect(jobHistory(b, keyed)).toEqual(tiers);
    expect(jobLastJobs(b, keyed)).toEqual(history.lastJobs.a1);

    const picked = jobSuggestions(b, keyed, { symptom: 's2', failure: 'c2' });
    expect(picked.symptom).toEqual(rankCodes(tiers, 'Symptom', 's2', 'c2', new Set()));
    expect(picked.cause).toEqual(rankCodes(tiers, 'Cause', 's2', 'c2', new Set(['c3'])));
    expect(picked.remedy).toEqual(rankCodes(tiers, 'Remedy', 's2', 'c2', new Set()));
    // The cause chips use the picked symptom (S2), not the job's (S1); a code not on the phone's list is never offered.
    expect(picked.cause.map((s) => s.codeId)).toEqual(['c2']);
    expect(jobSuggestions(b, keyed, { symptom: 's1', failure: null }).cause.map((s) => s.codeId)).toEqual(['c1']);

    // No asset: the organization's history only. A copy from an older server has no history: no chips, no strip.
    const bare = job({ historyKey: { assetId: null, modelKey: null, categoryId: null } });
    expect(jobHistory(b, bare)).toEqual({ asset: [], model: [], category: [], organization: history.organization });
    expect(jobLastJobs(b, bare)).toEqual([]);
    expect(jobSuggestions(bundle({ codeHistory: undefined }), keyed, { symptom: 's1', failure: 'c1' })).toEqual({ symptom: [], cause: [], remedy: [] });
    expect(jobLastJobs(bundle({ codeHistory: undefined }), keyed)).toEqual([]);
  });

  it('clearing the symptom sends clearSymptom', () => {
    expect(symptomChange(job({ symptomId: 's1' }), null)).toEqual({ clearSymptom: true });
    expect(symptomChange(job({ symptomId: 's1' }), 's2')).toEqual({ symptomId: 's2' });
    expect(symptomChange(job({ symptomId: 's1' }), 's1')).toEqual({});
    expect(symptomChange(job({ symptomId: null }), null)).toEqual({});
    expect(symptomChange(job(), 's2')).toEqual({ symptomId: 's2' });
  });

  it("required codes block completion with the server's messages", async () => {
    // The server's own words (RequiredCodes.cs) and their Arabic (Localization/ar.json); vitest runs with cwd = web/.
    const server = fs.readFileSync(path.resolve(process.cwd(), '../server/FourC.Cmms.Api/Features/CodeQuality/RequiredCodes.cs'), 'utf8');
    const said = (name: string) => new RegExp(`${name} = "([^"]+)"`).exec(server)![1];
    const serverAr: Record<string, string> = JSON.parse(fs.readFileSync(path.resolve(process.cwd(), '../server/FourC.Cmms.Api/Localization/ar.json'), 'utf8'));
    const i = i18next.createInstance();
    await i.init({ lng: 'en', resources: { en: { translation: en }, ar: { translation: ar } }, interpolation: { escapeValue: false } });

    const rules = (requiredCodes: RequiredCodes) => ({ ...bundle().completionRules, requiredCodes });
    const all: RequiredCodes = { symptom: true, cause: true, remedy: true, workTypes: ['Corrective'], whenAssetWasDown: false };
    const empty = { symptom: null, failure: null, remedy: null, assetWasDown: false };
    for (const [lng, words] of [['en', (s: string) => s], ['ar', (s: string) => serverAr[s]]] as const) {
      const t = i.getFixedT(lng);
      expect(missingCodes(rules(all), job(), empty, t)).toEqual([words(said('NeedSymptom')), words(said('NeedCause')), words(said('NeedRemedy'))]);
      expect(missingCodes(rules({ ...all, symptom: false, remedy: false, workTypes: ['Breakdown'] }), job({ type: 'Breakdown' }), empty, t))
        .toEqual([words(said('NeedBreakdownCause'))]);
    }

    const t = i.getFixedT('en');
    // Other work needs the codes only when the asset was down (and the setting says so).
    const whenDown: RequiredCodes = { ...all, workTypes: ['Breakdown'], whenAssetWasDown: true };
    expect(missingCodes(rules(whenDown), job(), empty, t)).toEqual([]);
    expect(missingCodes(rules(whenDown), job(), { ...empty, assetWasDown: true }, t)).toHaveLength(3);
    expect(missingCodes(rules(all), job(), { symptom: 's1', failure: 'c1', remedy: 'r1', assetWasDown: false }, t)).toEqual([]);

    // A copy from an older server: only "cause on breakdown work".
    const old = { ...bundle().completionRules, failureCodeOnBreakdown: true };
    expect(missingCodes(old, job({ type: 'Breakdown' }), empty, t)).toEqual([said('NeedBreakdownCause')]);
    expect(missingCodes(old, job(), { ...empty, assetWasDown: true }, t)).toEqual([]);
    expect(missingCodes(undefined, job({ type: 'Breakdown' }), empty, t)).toEqual([]);
  });
});
