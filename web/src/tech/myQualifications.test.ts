import { describe, expect, it } from 'vitest';
import { qualificationLine, qualificationState } from './myQualifications';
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
    expect(qualificationLine(rec({ state: 'Ending', daysLeft: 10 }), say, date)).toBe('qual.state.ending:{"n":10}');
    expect(qualificationLine(rec({ state: 'Ended', expiresOn: '2026-11-30' }), say, date)).toBe('qual.state.ended:{"date":"<2026-11-30>"}');
    expect(qualificationLine(rec({ state: 'None' }), say, date)).toBe('qual.state.none');
  });
});
