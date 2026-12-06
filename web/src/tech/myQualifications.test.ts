import { describe, expect, it } from 'vitest';
import { qualificationLine, qualificationState, showMyQualifications, sortedQualifications } from './myQualifications';
import type { MyQualification } from './types';

const rec = (extra: Partial<MyQualification>): MyQualification => ({ qualificationId: 'q1', name: 'Electrical licence', kind: 'Licence', number: 'EL-1', issuedOn: '2025-01-01', expiresOn: '2027-12-31', state: 'Valid', fileIds: [], ...extra });
const say = (key: string, o?: Record<string, unknown>) => (o ? `${key}:${JSON.stringify(o)}` : key);
const date = (d: string) => `<${d}>`;

describe('my qualification states', () => {
  it('gives each state the date or days the web labels need', () => {
    expect(qualificationState(rec({}))).toEqual({ status: 'Valid', on: null, daysLeft: null });
    expect(qualificationState(rec({ state: 'Ending', daysLeft: 10 }))).toEqual({ status: 'Ending', on: '2027-12-31', daysLeft: 10 });
    expect(qualificationState(rec({ state: 'Ended', expiresOn: '2026-11-30' }))).toEqual({ status: 'Ended', on: '2026-11-30', daysLeft: null });
    expect(qualificationState(rec({ state: 'NotStarted', issuedOn: '2027-01-05' }))).toEqual({ status: 'NotStarted', on: '2027-01-05', daysLeft: null });
  });

  it('reads the states the way the web does, with its words', () => {
    expect(qualificationLine(rec({}), say, date)).toBe('qual.state.valid');
    expect(qualificationLine(rec({ state: 'Ending', daysLeft: 10 }), say, date)).toBe('qual.state.ending:{"count":10}');
    expect(qualificationLine(rec({ state: 'Ended', expiresOn: '2026-11-30' }), say, date)).toBe('qual.state.ended:{"date":"<2026-11-30>"}');
    expect(qualificationLine(rec({ state: 'None' }), say, date)).toBe('qual.state.none');
  });
});

describe('the My qualifications button on the phone home screen (R4-I2)', () => {
  it('is hidden until the person has a qualification recorded', () => {
    expect(showMyQualifications({ myQualifications: [] })).toBe(false);
    expect(showMyQualifications({})).toBe(false);
    expect(showMyQualifications(null)).toBe(false);
    expect(showMyQualifications({ myQualifications: [rec({})] })).toBe(true);
  });
});

describe('my qualifications in the reader\'s language (R4-M7)', () => {
  const list = [rec({ qualificationId: 'a', name: 'Welding', nameAr: 'لحام' }), rec({ qualificationId: 'b', name: 'First aid', nameAr: 'إسعافات أولية' }), rec({ qualificationId: 'c', name: 'Crane', nameAr: null })];
  it('picks and sorts by the English name', () => {
    expect(sortedQualifications(list, 'en').map((q) => q.shown)).toEqual(['Crane', 'First aid', 'Welding']);
  });
  it('picks the Arabic name, falling back to the main one, and sorts by what is shown', () => {
    const shown = sortedQualifications(list, 'ar').map((q) => q.shown);
    expect(shown).toContain('لحام');
    expect(shown).toContain('إسعافات أولية');
    expect(shown).toContain('Crane');
    expect(shown.indexOf('إسعافات أولية')).toBeLessThan(shown.indexOf('لحام'));
  });
});
