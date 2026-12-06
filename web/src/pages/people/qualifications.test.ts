import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import type { TFunction } from 'i18next';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderSeeded } from '@/test/render';
import type { ReportDef } from '@/api/types';
import { choicesFromView, paramsFromChoices, type ViewChoices } from '@/pages/reports/savedReports';
import { printFilters } from '@/pages/reports/printFilters';
import {
  choiceSelect, crewTypeBody, expiringDays, toolLookupParams, crewTypeValues, qualificationValues, defaultExpiry, kindLabel, newRecordValues, recordBody, renewValues, savedWarnings, showEndedArg, showEndedTicked, stateChip, stateColor, stateLabel,
  showPicker, teamBody, usedByLine, toolFields, toolLineCost, toolPartChoices, toolsBody, type Qualification,
} from './qualifications';
import { QualificationsTab } from './QualificationsTab';
import { CrewTypesTab } from './CrewTypesTab';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');
const at = (tree: unknown, path: string): unknown => path.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
const fmt = (d: string) => d;

describe('default expiry', () => {
  it('is the validity in months, less a day', () => {
    expect(defaultExpiry('2026-01-10', 36)).toBe('2029-01-09');
    expect(defaultExpiry('2026-01-31', 1)).toBe('2026-02-27');
  });
  it('is none without a validity', () => {
    expect(defaultExpiry('2026-01-10', null)).toBeNull();
    expect(defaultExpiry('2026-01-10')).toBeNull();
    expect(defaultExpiry('', 12)).toBeNull();
  });
});

describe('how a qualification state reads', () => {
  it('reads in English', () => {
    expect(stateLabel({ status: 'Valid' }, tEn, fmt)).toBe('Valid');
    expect(stateLabel({ status: 'Ending', daysLeft: 10 }, tEn, fmt)).toBe('Ending in 10 days');
    expect(stateLabel({ status: 'Ending', daysLeft: 1 }, tEn, fmt)).toBe('Ending in 1 day');
    expect(stateLabel({ status: 'Ending', daysLeft: 0 }, tEn, fmt)).toBe('Ends today');
    expect(stateLabel({ status: 'Ended', on: '2026-03-01' }, tEn, fmt)).toBe('Ended on 2026-03-01');
    expect(stateLabel({ status: 'NotStarted', on: '2026-09-01' }, tEn, fmt)).toBe('Starts on 2026-09-01');
    expect(stateLabel({ status: 'None' }, tEn, fmt)).toBe('None recorded');
  });
  it('reads in Arabic, with the server\'s words', () => {
    expect(stateLabel({ status: 'Valid' }, tAr, fmt)).toBe('ساري');
    expect(stateLabel({ status: 'Ending', daysLeft: 10 }, tAr, fmt)).toBe('تنتهي الصلاحية خلال 10 أيام'); // 3 to 10 take the plural (R3-M2)
    expect(stateLabel({ status: 'Ended', on: '2026-03-01' }, tAr, fmt)).toBe('انتهت الصلاحية في 2026-03-01');
    expect(stateLabel({ status: 'NotStarted', on: '2026-09-01' }, tAr, fmt)).toBe('تبدأ الصلاحية في 2026-09-01');
    expect(stateLabel({ status: 'None' }, tAr, fmt)).toBe('لا يوجد سجل');
  });
  it('has short chips in both languages', () => {
    expect(stateChip('Ended', tEn)).toBe('Ended');
    expect(stateChip('Ended', tAr)).toBe('انتهت الصلاحية');
    expect(stateChip('Ending', tAr)).toBe('تنتهي الصلاحية قريبًا');
    expect(stateChip('NotStarted', tAr)).toBe('تبدأ الصلاحية');
  });
  it('colours each state', () => {
    expect(stateColor('Valid')).toBe('green');
    expect(stateColor('Ending')).toBe('yellow');
    expect(stateColor('Ended')).toBe('red');
    expect(stateColor('NotStarted')).toBe('gray');
    expect(stateColor('None')).toBe('gray');
  });
  it('names the three kinds', () => {
    expect(kindLabel('Licence', tEn)).toBe('Licence');
    expect(kindLabel('Certificate', tEn)).toBe('Certificate');
    expect(kindLabel('Training', tEn)).toBe('Training');
    for (const k of ['Licence', 'Certificate', 'Training']) expect(kindLabel(k, tAr)).not.toBe(`qual.kind.${k}`);
  });
});

describe('the bodies the forms send', () => {
  const q: Qualification = { id: 'q1', code: 'EL1', name: 'Electrical licence', nameAr: null, kind: 'Licence', validityMonths: 36, remindDays: 30, isActive: true, rowVersion: 'rv' };
  it('renews a record from today with the qualification\'s validity', () => {
    const v = renewValues({ qualificationId: 'q1', number: 'A-77', issuedBy: 'Ministry' }, q, '2026-12-06');
    expect(v).toEqual({ qualificationId: 'q1', number: 'A-77', issuedOn: '2026-12-06', expiresOn: '2029-12-05', issuedBy: 'Ministry', notes: '' });
    expect(newRecordValues(q, '2026-12-06').expiresOn).toBe('2029-12-05');
    expect(newRecordValues(null, '2026-12-06').expiresOn).toBe('');
  });
  it('sends blank texts as none and a blank expiry as none', () => {
    expect(recordBody({ qualificationId: 'q1', number: ' ', issuedOn: '2026-12-06', expiresOn: '', issuedBy: '', notes: 'n' }, 'rv'))
      .toEqual({ qualificationId: 'q1', number: null, issuedOn: '2026-12-06', expiresOn: null, issuedBy: null, notes: 'n', rowVersion: 'rv' });
  });
  it('sends the crew type with its qualifications', () => {
    expect(crewTypeBody({ code: ' C1 ', name: 'Electrical crew', nameAr: '', qualificationIds: ['q1'], isActive: true })).toEqual({ code: 'C1', name: 'Electrical crew', nameAr: null, qualificationIds: ['q1'], isActive: true, rowVersion: undefined });
  });
  it('always sends the crew fields of a team and keeps the lead only while a member', () => {
    const base = { code: 'T1', name: 'Team', siteId: null, color: '', memberIds: ['e1', 'e2'], isActive: true, leadEmployeeId: 'e1', crewTypeId: 'c1' };
    expect(teamBody(base, 'rv')).toMatchObject({ managesCrew: true, leadEmployeeId: 'e1', crewTypeId: 'c1', color: null });
    expect(teamBody({ ...base, memberIds: ['e2'] }, 'rv').leadEmployeeId).toBeNull();
  });
  it('reads warnings of a save', () => {
    expect(savedWarnings({ id: 'x', warnings: ['a', '', 'b'] })).toEqual(['a', 'b']);
    expect(savedWarnings({ id: 'x' })).toEqual([]);
    expect(savedWarnings(null)).toEqual([]);
  });
});

describe('template tools and the part form', () => {
  it('costs a line from its hours, quantity and rate', () => {
    expect(toolLineCost({ quantity: 2, plannedHours: 1.5, rate: 10 })).toBe(30);
    expect(toolLineCost({ quantity: 2, plannedHours: '', rate: 10 })).toBe(0);
    expect(toolLineCost({ quantity: 1, plannedHours: 1, rate: null })).toBeNull();
  });
  it('sends one body line per tool, hours or none', () => {
    expect(toolsBody([{ partId: 'p1', label: 'x', quantity: 2, plannedHours: 1.5, rate: 3 }, { partId: 'p2', label: 'y', quantity: '', plannedHours: '', rate: null }]))
      .toEqual([{ partId: 'p1', quantity: 2, plannedHours: 1.5 }, { partId: 'p2', quantity: 1, plannedHours: null }]);
  });
  it('offers each tool part once, minus those already listed', () => {
    const units = [{ id: 'p2', partNumber: 'B', name: 'Crimper' }, { id: 'p1', partNumber: 'A', name: 'Drill' }, { id: 'p1', partNumber: 'A', name: 'Drill' }];
    expect(toolPartChoices(units)).toEqual([{ value: 'p1', label: 'A · Drill' }, { value: 'p2', label: 'B · Crimper' }]);
    expect(toolPartChoices(units, ['p1'])).toEqual([{ value: 'p2', label: 'B · Crimper' }]);
  });
  it('sends the tool flag and charge only for serial parts', () => {
    expect(toolFields(false, { isTool: true, toolRate: 5 })).toEqual({});
    expect(toolFields(true, { isTool: true, toolRate: 5 })).toEqual({ isTool: true, toolRate: 5 });
    expect(toolFields(true, { isTool: true, toolRate: '' })).toEqual({ isTool: true, toolRate: 0 });
  });
});

describe('editing a catalogue row', () => {
  it('is prefilled from the raw names, not the reader\'s language', () => {
    const q: Qualification = { id: 'q1', code: 'EL1', name: 'Electrical licence', nameAr: 'رخصة كهربائية', kind: 'Licence', validityMonths: 36, remindDays: 30, isActive: true, rowVersion: 'rv' };
    expect(qualificationValues(q)).toMatchObject({ name: 'Electrical licence', nameAr: 'رخصة كهربائية' });
    expect(crewTypeValues({ id: 'c1', code: 'E', name: 'Electrical crew', nameAr: 'طاقم كهرباء', qualificationIds: [], qualifications: [], isActive: true, teams: 0, missing: [], rowVersion: 'rv' }))
      .toMatchObject({ name: 'Electrical crew', nameAr: 'طاقم كهرباء' });
  });
});

describe('the tool picker, days and edit permission (fix round 1)', () => {
  it('sends what is typed to the part lookup', () => {
    expect(toolLookupParams('  drill ')).toEqual({ tool: 'true', search: 'drill' });
    expect(toolLookupParams('')).toEqual({ tool: 'true', search: undefined });
  });
  it('reads days as 30, 60 or 90, and anything else as 60', () => {
    expect(expiringDays('90')).toBe('90');
    expect(expiringDays(30)).toBe('30');
    expect(expiringDays('45')).toBe('60');
    expect(expiringDays(undefined)).toBe('60');
  });
  it('shows no edit controls without the permission', () => {
    const qs = renderSeeded(createElement(QualificationsTab, { editable: false }), [[['qualifications'], [{ id: 'q1', code: 'EL1', name: 'Electrical licence', nameAr: null, kind: 'Licence', validityMonths: 36, remindDays: 30, isActive: true, rowVersion: 'a' }]]]);
    const cs = renderSeeded(createElement(CrewTypesTab, { editable: false }), [[['crew-types'], [{ id: 'c1', code: 'E', name: 'Electrical crew', nameAr: null, qualificationIds: [], qualifications: [], isActive: true, teams: 0, missing: [], rowVersion: 'a' }]]]);
    for (const html of [qs, cs]) { expect(html).not.toContain('New qualification'); expect(html).not.toContain('New crew type'); expect(html).not.toContain('clickable-row'); }
    expect(qs).toContain('EL1');
    expect(cs).toContain('Electrical crew');
  });
});

describe('the catalogue tab', () => {
  it('shows the codes and the kind words', () => {
    const rows = [
      { id: 'q1', code: 'EL1', name: 'Electrical licence', nameAr: null, kind: 'Licence', validityMonths: 36, remindDays: 30, isActive: true, rowVersion: 'a', usedBy: { templates: 1, permitTypes: 0, people: 4 } },
      { id: 'q2', code: 'FA2', name: 'First aid', nameAr: null, kind: 'Training', validityMonths: 12, remindDays: 30, isActive: true, rowVersion: 'b', usedBy: { templates: 0, permitTypes: 1, people: 9 } },
    ];
    const html = renderSeeded(createElement(QualificationsTab, { editable: false }), [[['qualifications'], rows]]);
    expect(html).toContain('EL1');
    expect(html).toContain('FA2');
    expect(html).toContain('Electrical licence');
    expect(html).toContain('Licence');
    expect(html).toContain('Training');
  });
});

describe('locales (0.41.0)', () => {
  const keys = ['qual.state.valid', 'qual.state.ending_other', 'qual.state.ending_one', 'qual.state.ended', 'qual.state.starts', 'qual.state.none', 'qual.chip.ended', 'qual.chip.endingSoon', 'qual.chip.starts',
    'qual.kind.Licence', 'qual.kind.Certificate', 'qual.kind.Training', 'rep.cat.People', 'rep.endsWithin', 'rep.showEnded', 'rep.daysN'];
  it('has every new key in both languages', () => {
    for (const l of [en, ar]) for (const k of keys) expect(at(l, k), k).toBeTruthy();
  });
  it('has the e-mail events with a label and a description (F5)', () => {
    for (const l of [en, ar]) {
      for (const k of ['qualification_ending', 'tool_overdue']) {
        expect(at(l, `email.events.${k}.label`)).toBeTruthy();
        expect(at(l, `email.events.${k}.description`)).toBeTruthy();
      }
    }
    expect(at(en, 'email.events.qualification_ending.label')).toBe('Qualification ending');
    expect(at(en, 'email.events.tool_overdue.label')).toBe('Tool overdue');
    expect(at(ar, 'email.events.qualification_ending.label')).toBe('انتهاء صلاحية مؤهل');
    expect(at(ar, 'email.events.tool_overdue.label')).toBe('أداة متأخرة');
  });
  it('words the report choices as agreed', () => {
    expect(at(en, 'rep.cat.People')).toBe('People');
    expect(at(ar, 'rep.cat.People')).toBe('الأفراد');
    expect(at(en, 'rep.showEnded')).toBe('Show ended');
    expect(at(ar, 'rep.showEnded')).toBe('إظهار المنتهية');
    expect(at(en, 'rep.endsWithin')).toBe('Ends within');
    expect(at(ar, 'rep.endsWithin')).toBe('ينتهي خلال');
    expect(tEn('rep.daysN', { n: 60 })).toBe('60 days');
    expect(tAr('rep.daysN', { n: 60 })).toBe('60 يومًا');
  });
});

describe('the Expiring qualifications report (F11)', () => {
  const days = { name: 'days', type: 'select' as const, options: [{ value: '30', label: '30 days' }, { value: '60', label: '60 days' }, { value: '90', label: '90 days' }], default: '60' };
  const def: ReportDef = { key: 'expiring-qualifications', category: 'People', title: 'Expiring qualifications', description: '', permission: 'people.view', params: [
    days, { name: 'showEnded', type: 'bool' }, { name: 'siteId', type: 'site' }, { name: 'tradeId', type: 'trade' },
  ] };
  const view: ViewChoices = { hasRange: false, preset: '', from: '', to: '', siteId: '', days: '90', tradeId: 't1', showEnded: 'false' };

  it('offers 30, 60 and 90 days and starts on 60', () => {
    expect(choiceSelect(days, null)).toEqual({ data: days.options, value: '60' });
    expect(choiceSelect(days, '90').value).toBe('90');
    expect(choiceSelect(days, '45').value).toBe('60');
  });
  it('sends false when show-ended is unticked, and nothing when it is ticked', () => {
    expect(showEndedArg(false)).toBe('false');
    expect(showEndedArg(true)).toBeUndefined();
    expect(showEndedTicked('false')).toBe(false);
    expect(showEndedTicked(undefined)).toBe(true);
    expect(showEndedTicked('true')).toBe(true);
  });
  it('saves the trade and an unticked show-ended and reopens them', () => {
    const saved = choicesFromView(view);
    expect(saved.tradeId).toBe('t1');
    expect(saved.showEnded).toBe(false);
    const params = paramsFromChoices(saved);
    expect(params.tradeId).toBe('t1');
    expect(params.showEnded).toBe('false');
    expect(showEndedTicked(params.showEnded)).toBe(false);
    expect(paramsFromChoices(choicesFromView({ ...view, showEnded: '' })).showEnded).toBeUndefined();
    expect(choicesFromView({ ...view, showEnded: '' }).showEnded).toBeNull();
  });
  it('prints the trade, the days and show-ended among the filters', () => {
    const t = ((k: string, v?: Record<string, unknown>) => (v ? `${k}${JSON.stringify(v)}` : k)) as unknown as TFunction;
    const lines = printFilters(def, { days: '90', tradeId: 't1', showEnded: 'false' }, { trade: 'Electrical' }, t);
    expect(lines).toContain('rep.trade: Electrical');
    expect(lines).toContain('rep.endsWithin: rep.daysN{"n":"90"}');
    expect(lines).toContain('rep.showEnded: common.no');
    expect(printFilters(def, { days: '60' }, {}, t)).toContain('rep.showEnded: common.yes');
    expect(printFilters(def, { days: '45' }, {}, t)).toContain('rep.endsWithin: rep.daysN{"n":"60"}');
  });
});

describe('a 0.41.0 picker in an older form shows only once something is set up', () => {
  it('is hidden until its list has loaded', () => {
    expect(showPicker(undefined, false)).toBe(false);
    expect(showPicker(null, true)).toBe(false);
  });
  it('is hidden when there is nothing to pick and nothing saved', () => {
    expect(showPicker([], false)).toBe(false);
  });
  it('shows when there is something to pick, or a value is already saved (so it can be cleared)', () => {
    expect(showPicker([{ value: 'q1', label: 'EL1' }], false)).toBe(true);
    expect(showPicker([], true)).toBe(true);
  });
});

describe('counts read in their plural forms (R3-M2)', () => {
  it('says one person, not one people, after logging crew hours', () => {
    expect(tEn('qual.crewHours.logged', { count: 1 })).toBe('Hours logged for 1 person.');
    expect(tEn('qual.crewHours.logged', { count: 3 })).toBe('Hours logged for 3 people.');
    expect(at(en, 'qual.crewHours.logged_one')).toBeTruthy();
    expect(tAr('qual.crewHours.logged', { count: 2 })).toBe('سُجلت الساعات لشخصين.');
    expect(tAr('qual.crewHours.logged', { count: 5 })).toBe('سُجلت الساعات لـ5 أشخاص.');
  });
  it('gives each count of the used-by line its own form', () => {
    expect(usedByLine({ templates: 1, permitTypes: 2, people: 0 }, tEn)).toBe('1 template, 2 permit types, 0 people');
    expect(usedByLine({ templates: 1, permitTypes: 2, people: 11 }, tAr)).toBe('قالب واحد، نوعا تصريح، 11 شخصًا');
  });
  it('reads the days left in Arabic plural forms', () => {
    expect(stateLabel({ status: 'Ending', daysLeft: 1 }, tAr, fmt)).toBe('تنتهي الصلاحية خلال يوم واحد');
    expect(stateLabel({ status: 'Ending', daysLeft: 2 }, tAr, fmt)).toBe('تنتهي الصلاحية خلال يومين');
    expect(stateLabel({ status: 'Ending', daysLeft: 5 }, tAr, fmt)).toBe('تنتهي الصلاحية خلال 5 أيام');
    expect(stateLabel({ status: 'Ending', daysLeft: 30 }, tAr, fmt)).toBe('تنتهي الصلاحية خلال 30 يومًا');
  });
});
