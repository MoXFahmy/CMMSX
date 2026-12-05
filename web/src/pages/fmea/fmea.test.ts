import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderHtml } from '@/test/render';
import type { FailureModeDetail, FailureModeRow, FmeaHistoryView } from '@/api/types';
import { DETECTION_HINTS, OCCURRENCE_HINTS, SEVERITY_HINTS, bandColor, bandNameOf, bandOf, bandOfName, historyLine, readyToFill, toInput } from './fmea';
import { ModesTable } from './ModesTable';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');

describe('RPN bands (0.39.0)', () => {
  it('puts 200 and above in high, 100 to 199 in medium, and below 100 in low', () => {
    expect(bandOf(200)).toBe('high');
    expect(bandOf(199)).toBe('medium');
    expect(bandOf(100)).toBe('medium');
    expect(bandOf(99)).toBe('low');
    expect(bandOf(1000)).toBe('high');
  });
  it('colours high red, medium orange and low green', () => {
    expect(bandColor('high')).toBe('red');
    expect(bandColor('medium')).toBe('orange');
    expect(bandColor('low')).toBe('green');
  });
  it('reads the names the server writes (High, Medium, Low) without comparing them to the lowercase bands', () => {
    expect(bandOfName('High')).toBe('high');
    expect(bandOfName('Medium')).toBe('medium');
    expect(bandOfName('Low')).toBe('low');
    expect(bandColor(bandOfName('High'))).toBe('red');
    expect([200, 199, 100, 99].map(bandNameOf)).toEqual(['High', 'Medium', 'Medium', 'Low']);
  });
});

describe('the history line under Occurrence (0.39.0)', () => {
  const h = (over: Partial<FmeaHistoryView> = {}): FmeaHistoryView => ({ breakdowns: 9, countedAssets: 8, perAssetYear: 1.125, suggestedOccurrence: 7, ...over });
  it('says the breakdowns, the assets, the rate and what history suggests', () => {
    expect(historyLine(h(), tEn)).toBe('9 breakdowns on 8 assets in 12 months (1.1 per asset a year). History suggests 7');
    expect(historyLine(h(), tAr)).toBe('9 أعطال على 8 أصول خلال 12 شهرًا (1.1 لكل أصل سنويًا). يقترح السجل 7');
  });
  it('uses the singular for one breakdown on one asset', () => {
    expect(historyLine(h({ breakdowns: 1, countedAssets: 1, perAssetYear: 1, suggestedOccurrence: 7 }), tEn)).toBe('1 breakdown on 1 asset in 12 months (1 per asset a year). History suggests 7');
  });
  it('asks to link cause codes when there is no suggestion', () => {
    const none = h({ breakdowns: 0, countedAssets: 0, perAssetYear: null, suggestedOccurrence: null });
    expect(historyLine(none, tEn)).toBe('Link failure codes to see history');
    expect(historyLine(none, tAr)).toBe('اربط رموز الأسباب لرؤية السجل');
  });
});

describe('toInput (0.39.0)', () => {
  const detail: FailureModeDetail = {
    id: 'm1', assetCategoryId: 'c1', sequence: 2, name: 'Bearing seizes', nameAr: 'تعطل المحمل', effect: 'Stops', causes: 'No grease', controls: 'Vibration check',
    severity: 8, occurrence: 6, detection: 5, rpn: 240, band: 'High', severe: false, isActive: true, source: 'Manual',
    codes: [{ id: 'k1', code: 'BRG', name: 'Bearing', isActive: true }, { id: 'k2', code: 'OLD', name: 'Old cause', isActive: false }],
    tasks: [
      { id: 't1', sequence: 1, description: 'Grease the bearing', descriptionAr: null, strategy: 'Service', frequency: 3, unit: 'Month', tradeId: 'tr1', estimatedHours: 0.5,
        steps: [{ description: 'Clean the nipple', descriptionAr: 'نظف', type: 'Check', unit: null }, { description: 'Grease shots', descriptionAr: null, type: 'Number', unit: 'shots' }],
        template: { id: 'p1', code: 'PM-1', name: 'Grease' } },
      { id: 't2', sequence: 2, description: 'Run it', descriptionAr: null, strategy: 'RunToFailure', frequency: null, unit: null, tradeId: null, estimatedHours: null, steps: [], template: null },
    ],
    history: { breakdowns: 0, countedAssets: 0, perAssetYear: null, suggestedOccurrence: null }, rowVersion: 'AAAB',
  };
  it('keeps the task ids so the templates stay linked, and maps the steps', () => {
    const input = toInput(detail);
    expect(input.tasks?.map((t) => t.id)).toEqual(['t1', 't2']);
    expect(input.tasks?.[0]).toEqual({
      id: 't1', description: 'Grease the bearing', descriptionAr: null, strategy: 'Service', frequency: 3, unit: 'Month', tradeId: 'tr1', estimatedHours: 0.5,
      steps: [{ description: 'Clean the nipple', descriptionAr: 'نظف', type: 'Check', unit: null }, { description: 'Grease shots', descriptionAr: null, type: 'Number', unit: 'shots' }],
    });
    expect(input.tasks?.[1]).toMatchObject({ id: 't2', strategy: 'RunToFailure', frequency: null, unit: null, steps: [] });
  });
  it('keeps the ratings, texts, every linked code (even an inactive one) and the row version', () => {
    const input = toInput(detail);
    expect(input).toMatchObject({ assetCategoryId: 'c1', name: 'Bearing seizes', nameAr: 'تعطل المحمل', effect: 'Stops', causes: 'No grease', controls: 'Vibration check',
      severity: 8, occurrence: 6, detection: 5, isActive: true, failureCodeIds: ['k1', 'k2'], rowVersion: 'AAAB' });
  });
});

describe('the scale hints (0.39.0)', () => {
  it('has ten severity, ten detection and ten occurrence hint keys, 1 to 10', () => {
    expect(SEVERITY_HINTS).toEqual(Array.from({ length: 10 }, (_, i) => `fmea.severity.${i + 1}`));
    expect(DETECTION_HINTS).toEqual(Array.from({ length: 10 }, (_, i) => `fmea.detection.${i + 1}`));
    expect(OCCURRENCE_HINTS).toEqual(Array.from({ length: 10 }, (_, i) => `fmea.occurrence.${i + 1}`));
  });
  it('writes every hint in English and Arabic', () => {
    for (const key of [...SEVERITY_HINTS, ...DETECTION_HINTS, ...OCCURRENCE_HINTS]) {
      expect(tEn(key), key).not.toBe(key);
      expect(tAr(key), key).not.toBe(key);
      expect(tAr(key), key).not.toBe(tEn(key));
    }
    expect(tEn('fmea.severity.10')).toBe('Hazardous without warning: safety or the law');
    expect(tEn('fmea.detection.1')).toBe('Almost certain');
    expect(tEn('fmea.occurrence.7')).toBe('About once a year');
  });
});

describe('the words (0.39.0)', () => {
  const lookup = (tree: unknown, path: string) => path.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
  it.each([['en', en], ['ar', ar]] as const)('has the record type labels and the menu item in %s', (_name, tree) => {
    for (const key of ['activity.types.FailureMode', 'activity.types.FmeaProposal', 'activity.types.AssetCategory', 'nav.failureModes', 'fmea.rpnTip']) {
      expect(lookup(tree, key), key).toBeTruthy();
    }
  });
  it('labels the failure mode and the category as the spec says', () => {
    expect(en.activity.types).toMatchObject({ FailureMode: 'Failure mode', AssetCategory: 'Category' });
    expect(ar.activity.types).toMatchObject({ FailureMode: 'نمط الفشل' });
  });
  it('carries the RPN tooltip in English', () => {
    expect(tEn('fmea.rpnTip')).toBe('Risk priority number = severity × occurrence × detection');
  });
});

describe('the modes table (0.39.0)', () => {
  const row = (over: Partial<FailureModeRow> = {}): FailureModeRow => ({
    id: 'm1', sequence: 1, name: 'Bearing seizes', nameAr: null, severity: 9, occurrence: 7, detection: 4, rpn: 252, band: 'High', severe: true,
    codes: 2, breakdowns: 5, tasksAdopted: 1, tasks: 3, isActive: true, ...over,
  });
  const show = (rows: FailureModeRow[]) => renderHtml(createElement(ModesTable, { rows, onOpen: () => undefined }));
  it('shows the RPN of S 9, O 7, D 4 and flags Severity 9+', () => {
    const html = show([row()]);
    expect(html).toContain('252');
    expect(html).toContain('Severity 9+');
    expect(html).toContain('Bearing seizes');
  });
  it('shows adopted of total tasks and leaves the flag off a lower severity', () => {
    const html = show([row({ severity: 5, severe: false, rpn: 140, band: 'Medium' })]);
    expect(html).toContain('1 / 3');
    expect(html).not.toContain('Severity 9+');
  });
  it('says so when there are no failure modes', () => {
    expect(show([])).toContain('No failure modes yet');
  });
});

describe('when the editor fills its form (0.39.0)', () => {
  it('waits for fresh data, and fills only once', () => {
    expect(readyToFill(false, true, false)).toBe(false);
    expect(readyToFill(true, true, false)).toBe(false); // a cached copy while the server is asked again
    expect(readyToFill(true, false, false)).toBe(true);
    expect(readyToFill(true, false, true)).toBe(false);
  });
});
