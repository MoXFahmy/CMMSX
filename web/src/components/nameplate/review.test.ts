import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import type { NameplateReadingView, Proposal, ProposalRow } from '@/api/types';
import { ApiError } from '@/api/client';
import { renderHtml } from '@/test/render';
import { NameplateReview } from './NameplateReview';
import { alsoToSend, editAlso, editRow, initialAlso, initialRows, pollEvery, saveBody, saveErrors, toggleAlso, toggleRow, unitOf } from './review';

const row = (over: Partial<ProposalRow>): ProposalRow => ({
  field: 'x', label: 'X', current: null, proposed: null, display: null, asPrinted: null, state: 'NotOnPlate', ticked: false,
  converted: false, outOfRange: false, matchedId: null, isNewListEntry: false, ...over,
});

const proposal: Proposal = {
  rows: [
    row({ field: 'brand', label: 'Brand', proposed: 'WEG', display: 'WEG', state: 'New', ticked: true, matchedId: 'b1' }),
    row({ field: 'model', label: 'Model', proposed: 'W22', display: 'W22', state: 'New', ticked: true, isNewListEntry: true }),
    row({ field: 'serial', label: 'Serial number', current: 'S-1', proposed: 'S-1', display: 'S-1', state: 'Same' }),
    row({ field: 'power_kw', label: 'Power', current: '15', proposed: '18.5', display: '18.5 kW', asPrinted: '18.5 kW', state: 'Differs' }),
    row({ field: 'voltage_v', label: 'Voltage', proposed: '400/690', display: '400/690 V', asPrinted: '400/690 V', state: 'Check' }),
    row({ field: 'shaft_kw', label: 'Shaft power', proposed: '14.9', display: '14.9 kW', asPrinted: '20 hp', state: 'New', ticked: true, converted: true, outOfRange: true }),
    row({ field: 'speed_rpm', label: 'Speed', current: '1450', state: 'NotOnPlate' }),
  ],
  alsoOnPlate: 'IP55\nIns. class F',
};

const reading = (over: Partial<NameplateReadingView> = {}): NameplateReadingView => ({
  id: 'r1', assetId: 'a1', status: 'Ready', photoIds: ['p1', 'p2'], proposal, failure: null, canDiscard: true,
  createdAt: '2026-12-03T10:00:00Z', requestedByName: 'Admin', clientId: null, ...over,
});

const find = <T extends { field: string }>(rows: T[], field: string) => rows.find((r) => r.field === field)!;

describe('review rows', () => {
  it('initialRows keeps the server\'s ticks and starts each value at the plate\'s', () => {
    const rows = initialRows(proposal);
    expect(rows.map((r) => [r.field, r.ticked])).toEqual([
      ['brand', true], ['model', true], ['serial', false], ['power_kw', false], ['voltage_v', false], ['shaft_kw', true], ['speed_rpm', false],
    ]);
    expect(find(rows, 'power_kw').value).toBe('18.5');
    expect(find(rows, 'speed_rpm').value).toBeNull();
  });

  it('never ticks a same or not-on-the-plate row, whatever it says', () => {
    const odd: Proposal = { rows: [row({ field: 'serial', state: 'Same', ticked: true, proposed: 'S', current: 'S' }), row({ field: 'speed', ticked: true })], alsoOnPlate: '' };
    expect(initialRows(odd).every((r) => !r.ticked)).toBe(true);
  });

  it('editRow changes the value and ticks the row, clearing included', () => {
    let rows = initialRows(proposal);
    rows = editRow(rows, 'power_kw', '18');
    expect(find(rows, 'power_kw')).toMatchObject({ value: '18', ticked: true });
    rows = editRow(rows, 'voltage_v', '');
    expect(find(rows, 'voltage_v')).toMatchObject({ value: '', ticked: true });
    expect(find(rows, 'brand').value).toBe('WEG');
  });

  it('editRow leaves a same or not-on-the-plate row alone', () => {
    const rows = initialRows(proposal);
    expect(find(editRow(rows, 'serial', 'S-2'), 'serial')).toMatchObject({ value: 'S-1', ticked: false });
    expect(find(editRow(rows, 'speed_rpm', '1500'), 'speed_rpm')).toMatchObject({ value: null, ticked: false });
  });

  it('toggleRow flips a tick, and unticking the brand unticks the model', () => {
    let rows = initialRows(proposal);
    rows = toggleRow(rows, 'power_kw');
    expect(find(rows, 'power_kw').ticked).toBe(true);
    rows = toggleRow(rows, 'brand');
    expect(find(rows, 'brand').ticked).toBe(false);
    expect(find(rows, 'model').ticked).toBe(false);
    rows = toggleRow(rows, 'brand');
    expect(find(rows, 'brand').ticked).toBe(true);
    expect(find(rows, 'model').ticked).toBe(false); // ticking the brand again doesn't choose the model for the person
    expect(find(toggleRow(rows, 'serial'), 'serial').ticked).toBe(false);
  });

  it('saveBody sends only ticked rows with something to save, with their list matches', () => {
    let rows = initialRows(proposal);
    rows = toggleRow(rows, 'voltage_v');
    const body = saveBody(rows, 'IP55');
    expect(body).toEqual({
      values: [
        { field: 'brand', value: 'WEG', matchedId: 'b1' },
        { field: 'model', value: 'W22', matchedId: null },
        { field: 'voltage_v', value: '400/690', matchedId: null },
        { field: 'shaft_kw', value: '14.9', matchedId: null },
      ],
      alsoOnPlate: 'IP55',
    });
  });

  it('saveBody never sends same or not-on-the-plate rows, even if marked ticked', () => {
    const forced = initialRows(proposal).map((r) => ({ ...r, ticked: true }));
    expect(saveBody(forced, '').values.map((v) => v.field)).toEqual(['brand', 'model', 'power_kw', 'voltage_v', 'shaft_kw']);
  });

  it('saveBody drops the list match of a brand edited away from the plate, and keeps it when edited back', () => {
    let rows = editRow(initialRows(proposal), 'brand', 'WEG Motors');
    expect(saveBody(rows, '').values[0]).toEqual({ field: 'brand', value: 'WEG Motors', matchedId: null });
    rows = editRow(rows, 'brand', 'WEG');
    expect(saveBody(rows, '').values[0]).toEqual({ field: 'brand', value: 'WEG', matchedId: 'b1' });
  });

  it('saveBody sends "Also on the plate" as given: the text, "" to clear it, or null to leave the asset\'s as it is', () => {
    expect(saveBody([], 'Made in Brazil').alsoOnPlate).toBe('Made in Brazil');
    expect(saveBody(initialRows(proposal), '').alsoOnPlate).toBe('');
    expect(saveBody(initialRows(proposal), null).alsoOnPlate).toBeNull();
  });

  it('"Also on the plate" starts ticked with the proposal\'s text, and editing it ticks it', () => {
    const also = initialAlso(proposal);
    expect(also).toEqual({ text: 'IP55\nIns. class F', ticked: true });
    const unticked = toggleAlso(also);
    expect(unticked).toEqual({ text: 'IP55\nIns. class F', ticked: false });
    expect(toggleAlso(unticked).ticked).toBe(true);
    expect(editAlso(unticked, 'IP55')).toEqual({ text: 'IP55', ticked: true });
    expect(editAlso(unticked, '')).toEqual({ text: '', ticked: true }); // clearing is an edit too
  });

  it('"Also on the plate" is sent when ticked and left (null) when unticked', () => {
    const also = initialAlso(proposal);
    expect(saveBody(initialRows(proposal), alsoToSend(also)).alsoOnPlate).toBe('IP55\nIns. class F');
    expect(saveBody(initialRows(proposal), alsoToSend(toggleAlso(also))).alsoOnPlate).toBeNull();
    expect(alsoToSend(editAlso(toggleAlso(also), ''))).toBe('');
  });

  it('unitOf reads the unit from the plate value as shown', () => {
    expect(unitOf(find(proposal.rows, 'power_kw'))).toBe('kW');
    expect(unitOf(row({ proposed: '380..415', display: '380–415 V', state: 'New' }))).toBe('V');
    expect(unitOf(find(proposal.rows, 'brand'))).toBe('');
    expect(unitOf(find(proposal.rows, 'speed_rpm'))).toBe('');
  });
});

describe('polling and errors', () => {
  it('polls every 3 s while queued or being read, and stops otherwise', () => {
    expect(pollEvery(reading({ status: 'Queued' }))).toBe(3000);
    expect(pollEvery(reading({ status: 'Reading' }))).toBe(3000);
    for (const status of ['Ready', 'Failed', 'Saved', 'Discarded'] as const) expect(pollEvery(reading({ status }))).toBe(false);
    expect(pollEvery(undefined)).toBe(false);
  });

  it('stops when the reading is gone or out of reach, and keeps going through a dropped connection', () => {
    expect(pollEvery(reading({ status: 'Queued' }), new ApiError(404, 'Not found'))).toBe(false);
    expect(pollEvery(reading({ status: 'Queued' }), new ApiError(403, 'No'))).toBe(false);
    expect(pollEvery(reading({ status: 'Queued' }), new ApiError(0, 'No connection'))).toBe(3000);
  });

  it('saveErrors files the server\'s messages under each row\'s field', () => {
    const e = new ApiError(400, 'Invalid', { 'values.power_kw': 'Power has an invalid value.', alsoOnPlate: 'Too long.' });
    expect(saveErrors(e)).toEqual({ power_kw: 'Power has an invalid value.', alsoOnPlate: 'Too long.' });
    expect(saveErrors(new ApiError(409, 'This reading was already saved or discarded.'))).toBeNull();
    expect(saveErrors(new Error('boom'))).toBeNull();
  });
});

/** One row's markup: what is inside its data-row tag, up to the next row's tag (the tags' own attributes left out). */
const rowHtml = (html: string, field: string) =>
  (html.split(`data-row="${field}"`)[1]?.split('data-row=')[0] ?? '').replace(/^[^>]*>/, '').replace(/<[^>]*$/, '');
const text = (html: string) => html.replace(/<[^>]+>/g, ' ').replace(/[⁨⁩]/g, '').replace(/\s+/g, ' ');
/** A row's tick box tag ('' when it has none), whatever order its attributes come in. */
const tickBox = (rowMarkup: string) => rowMarkup.match(/<input[^>]*type="checkbox"[^>]*>/)?.[0] ?? '';

describe('NameplateReview', () => {
  const render = () => renderHtml(createElement(NameplateReview, { reading: reading(), onSave: async () => {}, onDiscard: async () => {} }));

  it('shows "Check" on an unsure value and "was → plate" on a different one, not the other way round', () => {
    const html = render();
    const check = text(rowHtml(html, 'voltage_v'));
    const differs = text(rowHtml(html, 'power_kw'));
    expect(check).toContain('Check');
    expect(check).not.toContain('was');
    expect(differs).toContain('was 15 kW → plate 18.5 kW');
    expect(differs).not.toContain('Check');
    expect(rowHtml(html, 'voltage_v')).toContain('data-mark="check"');
    expect(rowHtml(html, 'power_kw')).not.toContain('data-mark="check"');
  });

  it('shows a conversion, the range mark, same, not on the plate and a new list entry', () => {
    const html = render();
    expect(text(rowHtml(html, 'shaft_kw'))).toContain('20 hp → 14.9 kW');
    expect(text(rowHtml(html, 'shaft_kw'))).toContain('outside the usual range');
    expect(text(rowHtml(html, 'serial'))).toContain('same');
    expect(text(rowHtml(html, 'speed_rpm'))).toContain('not on the plate');
    expect(text(rowHtml(html, 'model'))).toContain('New model: W22');
    expect(text(rowHtml(html, 'brand'))).not.toContain('New brand');
  });

  it('gives ticks only to rows with something to save, ticked as proposed', () => {
    const html = render();
    expect(tickBox(rowHtml(html, 'serial'))).toBe('');
    expect(tickBox(rowHtml(html, 'speed_rpm'))).toBe('');
    expect(tickBox(rowHtml(html, 'brand'))).toMatch(/\schecked=""/);
    expect(tickBox(rowHtml(html, 'power_kw'))).not.toBe('');
    expect(tickBox(rowHtml(html, 'power_kw'))).not.toMatch(/\schecked=""/);
    expect(tickBox(rowHtml(html, 'alsoOnPlate'))).toMatch(/\schecked=""/); // "Also on the plate" has its own tick, ticked to start
  });

  it('shows the photos, "Also on the plate" and Discard only when the person may discard', () => {
    const html = render();
    expect(html).toContain('/api/attachments/p1/content');
    expect(html).toContain('/api/attachments/p2/content');
    expect(html).toContain('Also on the plate');
    expect(html).toContain('Ins. class F');
    expect(html).toContain('Discard');
    const kept = renderHtml(createElement(NameplateReview, { reading: reading({ canDiscard: false }), onSave: async () => {}, onDiscard: async () => {} }));
    expect(kept).not.toContain('Discard');
  });

  it('reads right to left in Arabic, with its own words for "Check" and "was → plate"', async () => {
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try {
      const html = render();
      expect(html).toContain('dir="rtl"');
      const check = text(rowHtml(html, 'voltage_v'));
      const differs = text(rowHtml(html, 'power_kw'));
      expect(check).toContain(i18n.t('nameplate.check'));
      expect(check).not.toContain('Check');
      expect(differs).toContain(i18n.t('nameplate.wasPlate', { current: '15 kW', plate: '18.5 kW' }));
      expect(differs).toContain('←');
      expect(differs).not.toContain('was');
      expect(i18n.t('nameplate.check')).not.toBe('Check');
    } finally { await i18n.changeLanguage(before); }
    expect(render()).toContain('dir="ltr"');
  });
});
