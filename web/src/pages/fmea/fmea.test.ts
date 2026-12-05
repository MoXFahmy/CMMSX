import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderHtml } from '@/test/render';
import type { AiStatus } from '@/components/aiStatus';
import { manualsState } from '@/components/aiStatus';
import type { FailureModeDetail, FailureModeRow, FmeaHistoryView, FmeaItemView, FmeaProposalDetail, FmeaProposalRow, ManualTemplateDraft } from '@/api/types';
import { ApiError } from '@/api/client';
import {
  ADOPT_MAX_LEAD_DAYS, DETECTION_HINTS, OCCURRENCE_HINTS, SEVERITY_HINTS, adoptCode, adoptOtherErrors, adoptPmCount, adoptSummary, earliestStart, nextManualCodes, refusalError, bandColor, bandNameOf, bandOf, bandOfName, clipName, historyLine, isWorking, manualCode, pageLabel, pageLink,
  linkedModesLine, pollEvery, readyToFill, showRetry, toInput, usablePage,
} from './fmea';
import { DraftReview, startTicked } from './DraftReview';
import { ManualReview } from './ManualReview';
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
    expect(historyLine(h(), tEn, 2)).toBe('9 breakdowns on 8 assets in 12 months (1.1 per asset a year). History suggests 7');
    expect(historyLine(h(), tAr, 2)).toBe('9 أعطال على 8 أصول خلال 12 شهرًا (1.1 لكل أصل سنويًا). يقترح السجل 7');
  });
  it('uses the singular for one breakdown on one asset', () => {
    expect(historyLine(h({ breakdowns: 1, countedAssets: 1, perAssetYear: 1, suggestedOccurrence: 7 }), tEn, 1)).toBe('1 breakdown on 1 asset in 12 months (1 per asset a year). History suggests 7');
  });
  it('asks to link cause codes when there is no suggestion and the mode links none', () => {
    const none = h({ breakdowns: 0, countedAssets: 0, perAssetYear: null, suggestedOccurrence: null });
    expect(historyLine(none, tEn, 0)).toBe('Link cause codes to see history');
    expect(historyLine(none, tAr, 0)).toBe('اربط رموز الأسباب لرؤية السجل');
  });
  it('says the category has no counted assets when cause codes are linked but there is still no suggestion', () => {
    const none = h({ breakdowns: 0, countedAssets: 0, perAssetYear: null, suggestedOccurrence: null });
    expect(historyLine(none, tEn, 3)).toBe('No counted assets in this category yet.');
    expect(historyLine(none, tAr, 3)).toBe('لا توجد أصول محتسبة في هذه الفئة بعد.');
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

describe('codes of the adopt dialog and the manual review (0.39.0)', () => {
  it('starts a template code from the category, the mode and the task', () => {
    expect(adoptCode('PUMP', 1, 2)).toBe('PUMP-12');
    expect(manualCode('PUMP', 3)).toBe('PUMP-M03');
    expect(manualCode('PUMP', 12)).toBe('PUMP-M12');
  });
  it('clips a long task text to the template name limit', () => {
    expect(clipName('x'.repeat(400))).toHaveLength(300);
    expect(clipName('Grease the bearing')).toBe('Grease the bearing');
  });
});

describe('how many PMs the adopt makes (0.39.0)', () => {
  it('makes one PM per ticked asset', () => {
    expect(adoptPmCount('perAsset', [12])).toBe(12);
    expect(adoptPmCount('perAsset', [5, 7, 0])).toBe(12);
  });
  it('makes one round per site, a new round every 100 assets', () => {
    expect(adoptPmCount('roundPerSite', [205, 2])).toBe(4);
    expect(adoptPmCount('roundPerSite', [100])).toBe(1);
    expect(adoptPmCount('roundPerSite', [101])).toBe(2);
    expect(adoptPmCount('roundPerSite', [0, 3])).toBe(1);
    expect(adoptPmCount('roundPerSite', [])).toBe(0);
  });
});

describe('the adopt summary line (0.39.0)', () => {
  it('says what will be made, with the singular PM', () => {
    expect(adoptSummary(true, 12, tEn)).toBe('Creates 1 template and 12 PMs');
    expect(adoptSummary(false, 12, tEn)).toBe('Creates 12 PMs');
    expect(adoptSummary(true, 0, tEn)).toBe('Creates 1 template');
    expect(adoptSummary(true, 1, tEn)).toBe('Creates 1 template and 1 PM');
    expect(adoptSummary(false, 0, tEn)).toBe('Links the task to the template.');
  });
  it('has the Arabic of each', () => {
    for (const [tpl, n] of [[true, 12], [false, 12], [true, 0], [true, 1], [false, 0]] as const) {
      const ar = adoptSummary(tpl, n, tAr);
      expect(ar, `${tpl} ${n}`).not.toContain('fmea.adopt');
      expect(ar).not.toBe(adoptSummary(tpl, n, tEn));
    }
    expect(adoptSummary(true, 0, tAr)).toBe('ينشئ قالبًا واحدًا');
    expect(adoptSummary(false, 0, tAr)).toBe('يربط المهمة بالقالب.');
  });
});

describe('the adopt dialog against the server rules (0.39.0)', () => {
  it('allows lead days up to 90, as the server', () => {
    expect(ADOPT_MAX_LEAD_DAYS).toBe(90);
  });
  it('starts the date picker 366 days before today, the earliest start the server takes', () => {
    const d = earliestStart(new Date(2026, 11, 5, 15, 30));
    expect([d.getFullYear(), d.getMonth(), d.getDate(), d.getHours(), d.getMinutes()]).toEqual([2025, 11, 4, 0, 0]);
    const leap = earliestStart(new Date(2028, 2, 1));
    expect([leap.getFullYear(), leap.getMonth(), leap.getDate()]).toEqual([2027, 2, 1]);
  });
  it('lists the field errors the dialog has no input for, and only those', () => {
    expect(adoptOtherErrors({ code: 'Code taken.', frequency: 'Too often.', pmTaskId: 'This task changed. Reload.', '': 'Too many PMs.' }))
      .toEqual(['This task changed. Reload.', 'Too many PMs.']);
    expect(adoptOtherErrors({ startDate: 'Too far back.', leadDays: 'Up to 90.', unit: 'Choose a unit.', assetIds: 'Pick one.', name: 'x', existingTemplateId: 'y' })).toEqual([]);
  });
  it('names the Every error in both languages', () => {
    expect(tEn('fmea.adopt.intervalNeeded')).toBe('Choose an interval for the PMs.');
    expect(tAr('fmea.adopt.intervalNeeded')).not.toBe('Choose an interval for the PMs.');
  });
});

describe('a refused add or dismiss (0.39.0)', () => {
  it('shows the server\'s own reasons, joined, instead of the generic validation title', () => {
    const err = refusalError(new ApiError(400, 'One or more validation errors occurred.', { 'items[0].code': 'Code PM-7 is already used.', 'items[2].failureCodeIds': 'A cause code was removed.' }));
    expect(err).toBeInstanceOf(Error);
    expect((err as Error).message).toBe('Code PM-7 is already used. A cause code was removed.');
  });
  it('leaves a refusal without field errors (a 409) as it is', () => {
    const conflict = new ApiError(409, 'This proposal was already handled. Reload.');
    expect(refusalError(conflict)).toBe(conflict);
    const blank = new ApiError(400, 'Bad request', { x: '  ' });
    expect(refusalError(blank)).toBe(blank);
    const other = new Error('offline');
    expect(refusalError(other)).toBe(other);
  });
});

describe('pages of a manual (0.39.0)', () => {
  it('labels a page "p. 7" and an unknown page "page ?"', () => {
    expect(pageLabel(7, tEn)).toBe('p. 7');
    expect(pageLabel(null, tEn)).toBe('page ?');
    expect(pageLabel(null, tAr)).toBe('الصفحة ؟');
    expect(pageLabel(7, tAr)).toBe('ص 7');
  });
  it('links to the manual at the page', () => {
    expect(pageLink('a1', 7)).toBe('/api/attachments/a1/content#page=7');
    expect(pageLink('a1', 7).endsWith('#page=7')).toBe(true);
  });
  it('never guesses a page: missing, 0, negative, fractional, past the end, or a page count outside 1 to 600 are all unknown', () => {
    expect(usablePage(7, 40)).toBe(7);
    expect(usablePage(40, 40)).toBe(40);
    expect(usablePage(1, 600)).toBe(1);
    expect(usablePage(null, 40)).toBeNull();
    expect(usablePage(undefined, 40)).toBeNull();
    expect(usablePage(0, 40)).toBeNull();
    expect(usablePage(-3, 40)).toBeNull();
    expect(usablePage(2.5, 40)).toBeNull();
    expect(usablePage(41, 40)).toBeNull();
    expect(usablePage(7, null)).toBeNull();
    expect(usablePage(7, 0)).toBeNull();
    expect(usablePage(7, 601)).toBeNull();
  });
});

describe('the proposals lists refresh by themselves while something works (0.39.0)', () => {
  const row = (status: FmeaProposalRow['status'], over: Partial<FmeaProposalRow> = {}): FmeaProposalRow => ({
    id: status, kind: 'Draft', status, attachmentId: null, fileName: null, requestedByName: 'Sara', createdAt: '2026-12-05T10:00:00Z', error: null, canRetry: false, open: 0, added: 0, dismissed: 0, ...over,
  });
  it('polls while any row is Queued or Reading, and stops when none is', () => {
    expect(isWorking([row('Ready'), row('Queued')])).toBe(true);
    expect(isWorking([row('Reading')])).toBe(true);
    expect(isWorking([row('Ready'), row('Failed'), row('Closed')])).toBe(false);
    expect(isWorking(undefined)).toBe(false);
    expect(pollEvery([row('Queued')])).toBe(4000);
    expect(pollEvery([row('Ready')])).toBe(false);
    expect(pollEvery([])).toBe(false);
  });
  it('offers Try again only to a person who manages, on a failed row the server says can be retried', () => {
    expect(showRetry(row('Failed', { canRetry: true }), true)).toBe(true);
    expect(showRetry(row('Failed', { canRetry: false }), true)).toBe(false);
    expect(showRetry(row('Failed', { canRetry: true }), false)).toBe(false);
    expect(showRetry(row('Ready', { canRetry: true }), true)).toBe(false);
  });
});

describe('Read with AI (0.39.0)', () => {
  const status = (manuals: Partial<AiStatus['manuals']> = {}, over: Partial<AiStatus> = {}): AiStatus => ({
    configured: true, enabled: true, ceiling: 300, limit: 300, used: 0, renewsOn: '2027-01-01',
    readings: { available: true, ceiling: 2000, limit: 2000, used: 5, renewsOn: '2027-01-01' },
    manuals: { available: true, ceiling: 20, limit: 20, used: 0, renewsOn: '2027-01-01', ...manuals }, ...over,
  });
  it('shows the button when AI is on and the manual limit is above 0', () => {
    expect(manualsState(status())).toBe('ready');
  });
  it('hides it when AI is off, not set up, or the manual limit is 0', () => {
    expect(manualsState(status({}, { enabled: false }))).toBe('hidden');
    expect(manualsState(status({}, { configured: false }))).toBe('hidden');
    expect(manualsState(status({ limit: 0, available: false }))).toBe('hidden');
    expect(manualsState(undefined)).toBe('hidden');
  });
  it('shows it disabled when this month\'s readings are used up', () => {
    expect(manualsState(status({ used: 20, available: false }))).toBe('usedUp');
  });
});

describe('the draft review (0.39.0)', () => {
  const mode = (id: string, name: string, already: boolean, state: FmeaItemView['state'] = 'Open'): FmeaItemView => ({
    id, sequence: 1, kind: 'Mode', state, createdId: null,
    payload: { name, effect: 'Stops', causes: 'No grease', controls: null, severity: 8, occurrence: 6, detection: 5, ratingReason: 'Seizure stops the line', failureCodeIds: [], alreadyInFmea: already,
      tasks: [{ description: 'Grease it', strategy: 'Service', frequency: 3, unit: 'Month', estimatedHours: 1, steps: [] }] },
  });
  const detail = (items: FmeaItemView[]): FmeaProposalDetail => ({ id: 'p1', kind: 'Draft', status: 'Ready', assetCategoryId: 'c1', categoryCode: 'PUMP', attachmentId: null, fileName: null, pageCount: null, error: null, items });
  const items = [mode('i1', 'Bearing seizes', false), mode('i2', 'Seal leaks', true), mode('i3', 'Motor trips', false, 'Added')];
  it('ticks every open mode except one the FMEA already has', () => {
    expect([...startTicked(items)]).toEqual(['i1']);
  });
  it('shows the ratings, the reason, the RPN and "Already in the FMEA"', () => {
    const html = renderHtml(createElement(DraftReview, { detail: detail(items), canManage: true, act: async () => true, onClose: () => undefined }));
    expect(html).toContain('Bearing seizes');
    expect(html).toContain('Severity 8, occurrence 6, detection 5');
    expect(html).toContain('Seizure stops the line');
    expect(html).toContain('240');
    expect(html).toContain('Already in the FMEA');
    expect(html).toContain('Add ticked');
    expect(html).toContain('Dismiss the rest');
    expect((html.match(/checked=""/g) ?? []).length).toBe(1);
  });
});

describe('the manual review (0.39.0)', () => {
  const template = (over: Partial<ManualTemplateDraft> = {}): ManualTemplateDraft => ({
    name: 'Quarterly belt check', frequency: 3, unit: 'Month', trade: null, estimatedHours: 1, page: null, quote: null,
    steps: [{ text: 'Check the belt tension', type: 'Check', unit: null, page: null }], ...over,
  });
  const detail = (draft: ManualTemplateDraft, pageCount: number | null = 40): FmeaProposalDetail => ({
    id: 'p2', kind: 'Manual', status: 'Ready', assetCategoryId: 'c1', categoryCode: 'PUMP', attachmentId: 'a1', fileName: 'pump.pdf', pageCount, error: null,
    items: [{ id: 'i1', sequence: 1, kind: 'Template', state: 'Open', createdId: null, payload: draft }],
  });
  const show = (d: FmeaProposalDetail) => renderHtml(createElement(ManualReview, { detail: d, canAdd: true, canDismiss: true, act: async () => true, onClose: () => undefined }));
  it('shows "page ?" and no Open page link for a step whose page is null', () => {
    const html = show(detail(template()));
    expect(html).toContain('Check the belt tension');
    expect(html).toContain('page ?');
    expect(html).not.toContain('Open page');
    expect(html).not.toContain('#page=');
  });
  it('links a known page in a new tab, and shows page ? for pages outside the document', () => {
    const html = show(detail(template({ page: 12, steps: [
      { text: 'Check the belt tension', type: 'Check', unit: null, page: 7 },
      { text: 'Past the end', type: 'Check', unit: null, page: 99 },
      { text: 'Page zero', type: 'Check', unit: null, page: 0 },
      { text: 'Negative page', type: 'Check', unit: null, page: -4 },
    ] })));
    expect((html.match(/Open page/g) ?? []).length).toBe(2); // the template's page 12 and the step's page 7
    expect(html).toContain('/api/attachments/a1/content#page=7');
    expect(html).toContain('/api/attachments/a1/content#page=12');
    expect(html).toContain('target="_blank"');
    expect((html.match(/page \?/g) ?? []).length).toBe(3);
  });
  it('shows page ? everywhere when the page count is outside 1 to 600', () => {
    const html = show(detail(template({ page: 3, steps: [{ text: 'A step', type: 'Check', unit: null, page: 3 }] }), 700));
    expect(html).not.toContain('Open page');
    expect((html.match(/page \?/g) ?? []).length).toBe(2);
  });
  it('starts the code and name from the manual and offers the page numbers option, on', () => {
    const html = show(detail(template()));
    expect(html).toContain('PUMP-M01');
    expect(html).toContain('Add page numbers to steps');
    expect(html).toContain('Add ticked');
    expect(html).toContain('Dismiss the rest');
  });
});

describe('the words of the adopt, manuals and proposals screens (0.39.0)', () => {
  const lookup = (tree: unknown, path: string) => path.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
  const keys = ['fmea.aiDraft', 'fmea.adopt.title', 'fmea.adopt.selectNone', 'fmea.manuals.readWithAi', 'fmea.manuals.upload', 'fmea.proposals.tryAgain', 'fmea.proposals.status.Ready', 'fmea.draftReview.already',
    'fmea.draftReview.addTicked', 'fmea.draftReview.dismissRest', 'fmea.manualReview.openPage', 'fmea.manualReview.pageNumbers', 'fmea.page', 'fmea.pageUnknown'];
  it.each([['en', en], ['ar', ar]] as const)('has the keys in %s', (_name, tree) => {
    for (const key of keys) expect(lookup(tree, key), key).toBeTruthy();
  });
  it('words the buttons as the brief says', () => {
    expect(tEn('fmea.adopt.button')).toBe('Make template and PMs');
    expect(tEn('fmea.draftReview.addTicked')).toBe('Add ticked');
    expect(tEn('fmea.draftReview.dismissRest')).toBe('Dismiss the rest');
    expect(tEn('fmea.manualReview.openPage')).toBe('Open page');
    expect(tEn('fmea.proposals.tryAgain')).toBe('Try again');
  });
});

describe('the next free manual codes (0.39.0)', () => {
  it('numbers on from the highest code in use', () => {
    expect(nextManualCodes('PUMP', ['PUMP-M01', 'PUMP-M02'], 1)).toEqual(['PUMP-M03']);
    expect(nextManualCodes('PUMP', ['PUMP-M01', 'PUMP-M07', 'FAN-M09', 'PUMP-12'], 2)).toEqual(['PUMP-M08', 'PUMP-M09']);
    expect(nextManualCodes('PUMP', [], 2)).toEqual(['PUMP-M01', 'PUMP-M02']);
    expect(nextManualCodes('PUMP', ['pump-m02'], 1)).toEqual(['PUMP-M03']);
  });
});

describe('the manual review without PM rights (0.39.0)', () => {
  const detail: FmeaProposalDetail = {
    id: 'p3', kind: 'Manual', status: 'Ready', assetCategoryId: 'c1', categoryCode: 'PUMP', attachmentId: 'a1', fileName: 'pump.pdf', pageCount: 40, error: null,
    items: [{ id: 'i1', sequence: 1, kind: 'Template', state: 'Open', createdId: null, payload: { name: 'Belt check', frequency: null, unit: null, trade: null, estimatedHours: null, page: null, quote: null, steps: [] } }],
  };
  const show = (canAdd: boolean) => renderHtml(createElement(ManualReview, { detail, canAdd, canDismiss: true, act: async () => true, onClose: () => undefined }));
  it('hides Add ticked, starts unticked and lets the ticks choose what to dismiss', () => {
    const html = show(false);
    expect(html).not.toContain('Add ticked');
    expect(html).toContain('Dismiss ticked');
    expect((html.match(/checked=""/g) ?? []).length).toBe(0);
    expect(html).not.toMatch(/<input[^>]*type="checkbox"[^>]*disabled/);
  });
  it('starts ticked with Add ticked for a person who can add', () => {
    const html = show(true);
    expect(html).toContain('Add ticked');
    expect((html.match(/checked=""/g) ?? []).length).toBeGreaterThanOrEqual(1);
  });
});

describe('linked modes line on the cause codes (0.39.0)', () => {
  it('reads "Pumps: Bearing seizure · Fans: Bearing noise" and finds a code\'s modes', () => {
    const rows = [{ failureCodeId: 'a', modes: ['Pumps: Bearing seizure', 'Fans: Bearing noise'] }, { failureCodeId: 'b', modes: [] }];
    expect(linkedModesLine(rows, 'a')).toBe('Pumps: Bearing seizure · Fans: Bearing noise');
    expect(linkedModesLine(rows, 'b')).toBeNull();
    expect(linkedModesLine(rows, 'zzz')).toBeNull();
    expect(linkedModesLine(undefined, 'a')).toBeNull();
  });
});
