import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderHtml } from '@/test/render';
import type { PmReviewRow } from '@/api/types';
import { applyAsk, applyBody, canApply, intervalLabel, reviewParams, suggestionColor } from './review';
import { ReviewTable } from './ReviewTab';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');

const row = (over: Partial<PmReviewRow> = {}): PmReviewRow => ({
  scheduleId: 's1', code: 'PM-0007', name: 'Pump greasing', siteName: 'Main plant', templateName: 'Grease the pump', assetsCovered: 3,
  frequency: 1, unit: 'Month', suggestedFrequency: 15, suggestedUnit: 'Day', suggestion: 'Shorten', compliance: 11 / 12, completedVisits: 11, findings: 2, linkedBreakdowns: 3,
  reasons: ['3 breakdowns on PUMP-01 linked to Bearing seizure, which this PM\'s template addresses.', '11 of 12 PMs done on time (92%).', 'Suggest every 15 days instead of every month.'],
  rowVersion: 'AAAA', ...over,
});

describe('intervalLabel (0.39.0)', () => {
  it('reads one as "every month" and others as a count, in English', () => {
    expect(intervalLabel(1, 'Month', tEn)).toBe('every month');
    expect(intervalLabel(15, 'Day', tEn)).toBe('every 15 days');
    expect(intervalLabel(3, 'Week', tEn)).toBe('every 3 weeks');
    expect(intervalLabel(5, 'Year', tEn)).toBe('every 5 years');
    expect(intervalLabel(1, 'Day', tEn)).toBe('every day');
    expect(intervalLabel(1, 'Week', tEn)).toBe('every week');
    expect(intervalLabel(1, 'Year', tEn)).toBe('every year');
  });
  it('counts the way the server counts Arabic: 1, 2, 3 to 10, 11 to 99, 100', () => {
    expect(intervalLabel(1, 'Month', tAr)).toBe('كل شهر');
    expect(intervalLabel(2, 'Month', tAr)).toBe('كل شهرين');
    expect(intervalLabel(3, 'Month', tAr)).toBe('كل 3 أشهر');
    expect(intervalLabel(10, 'Day', tAr)).toBe('كل 10 أيام');
    expect(intervalLabel(15, 'Day', tAr)).toBe('كل 15 يومًا');
    expect(intervalLabel(5, 'Year', tAr)).toBe('كل 5 سنوات');
    expect(intervalLabel(3, 'Week', tAr)).toBe('كل 3 أسابيع');
    expect(intervalLabel(100, 'Month', tAr)).toBe('كل 100 شهر');
  });
  it('has every form in both languages', () => {
    const forms = (o: Record<string, string>) => Object.keys(o).sort();
    expect(forms(en.pmReview.every)).toEqual(['Day_one', 'Day_other', 'Month_one', 'Month_other', 'Week_one', 'Week_other', 'Year_one', 'Year_other']);
    for (const u of ['Day', 'Week', 'Month', 'Year']) for (const f of ['one', 'two', 'few', 'many', 'other']) expect((ar.pmReview.every as Record<string, string>)[`${u}_${f}`]).toBeTruthy();
  });
});

describe('PM review helpers', () => {
  it('offers Apply only for a shorten or lengthen suggestion that carries an interval', () => {
    expect(canApply(row())).toBe(true);
    expect(canApply(row({ suggestion: 'Lengthen', suggestedFrequency: 2, suggestedUnit: 'Month' }))).toBe(true);
    expect(canApply(row({ suggestion: 'GetDone', suggestedFrequency: null, suggestedUnit: null }))).toBe(false);
    expect(canApply(row({ suggestion: 'None', suggestedFrequency: null, suggestedUnit: null }))).toBe(false);
    expect(canApply(row({ suggestedFrequency: null }))).toBe(false);
  });
  it('sends the suggested interval with the row version the review showed', () => {
    expect(applyBody(row())).toEqual({ frequency: 15, unit: 'Day', rowVersion: 'AAAA' });
  });
  it('asks with both intervals', () => {
    expect(applyAsk(row(), tEn)).toBe('Change PM-0007: every month → every 15 days?');
  });
  it('writes the interval change with the arrow of each language, as the apply question does', () => {
    expect(tEn('pmReview.change', { from: 'every month', to: 'every 15 days' })).toBe('every month → every 15 days');
    expect(tAr('pmReview.change', { from: 'a', to: 'b' })).toBe('a ← b');
    expect(applyAsk(row(), tAr)).toContain('←');
  });
  it('asks the server for the chosen suggestion: none chosen sends no filter', () => {
    expect(reviewParams({ siteId: null, suggestion: 'default', page: 1 })).toEqual({ siteId: undefined, suggestion: undefined, page: 1, pageSize: 100 });
    expect(reviewParams({ siteId: 's', suggestion: 'getDone', page: 2 })).toEqual({ siteId: 's', suggestion: 'getDone', page: 2, pageSize: 100 });
    expect(reviewParams({ siteId: null, suggestion: 'all', page: 1 }).suggestion).toBe('all');
  });
  it('colours get done red, shorten orange, lengthen teal and the rest gray', () => {
    expect(['GetDone', 'Shorten', 'Lengthen', 'None', 'TooNew'].map((s) => suggestionColor(s as PmReviewRow['suggestion']))).toEqual(['red', 'orange', 'teal', 'gray', 'gray']);
  });
});

describe('ReviewTable (0.39.0)', () => {
  const show = (rows: PmReviewRow[], can = true) => renderHtml(createElement(ReviewTable, { rows, canApply: can, onApply: () => {} }));
  it('shows the current and suggested interval and each reason on its own line', () => {
    const html = show([row()]);
    expect(html).toContain('every month → every 15 days');
    for (const reason of row().reasons) expect(html).toContain(reason.replace("'", '&#x27;'));
    expect(html).toContain('PM-0007');
    expect(html).toContain('Pump greasing');
    expect(html).toContain('Main plant');
    expect(html).toContain('Grease the pump');
    expect(html).toContain('92%');
    expect(html).toContain('href="/pm/schedules/s1"');
  });
  it('has an Apply button only for a person who can manage PMs and a row that can be applied', () => {
    expect(show([row()])).toContain('Apply');
    expect(show([row()], false)).not.toContain('>Apply<');
    expect(show([row({ suggestion: 'GetDone', suggestedFrequency: null, suggestedUnit: null })])).not.toContain('>Apply<');
  });
  it('shows no suggested interval when there is none, and a dash for compliance when no visit fell due', () => {
    const html = show([row({ suggestion: 'TooNew', suggestedFrequency: null, suggestedUnit: null, compliance: null, reasons: ['Too new to review: 1 PM due since it started.'] })]);
    expect(html).not.toContain('→');
    expect(html).toContain('every month');
    expect(html).toContain('Too new to review');
  });
  it('says so when there is nothing to review', () => {
    expect(show([])).toContain('No PMs to review');
  });
});
