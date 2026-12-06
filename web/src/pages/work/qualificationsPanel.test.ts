import { describe, expect, it } from 'vitest';
import { chipFor, gapLines, pickerOptions, type Gap } from '@/lib/qualificationCheck';
import { savedWarnings } from '@/pages/people/qualifications';
import { holderBlocked, holderMustBePicked, listAfterAdd, listAfterRemove, teamMembersToAdd } from './qualificationsPanel';

const gap = (employeeId: string, level: 'block' | 'warn', text: string): Gap => ({ employeeId, qualificationId: 'q1', level, text });

describe('the chip on an assignee row', () => {
  it('is red when any gap blocks, even if another only warns', () => {
    const gaps = [gap('e1', 'warn', 'Ali Hassan has no valid Training for this job: none recorded.'), gap('e1', 'block', "Ali Hassan can't be put on this job. Hot work needs a valid Electrical licence: none recorded.")];
    const chip = chipFor(gaps, 'e1');
    expect(chip?.color).toBe('red');
    expect(chip?.text).toBe("Ali Hassan can't be put on this job. Hot work needs a valid Electrical licence: none recorded.");
  });
  it('is yellow when the gaps only warn, and joins their sentences', () => {
    const chip = chipFor([gap('e1', 'warn', 'A.'), gap('e1', 'warn', 'B.')], 'e1');
    expect(chip).toEqual({ color: 'yellow', text: 'A. B.' });
  });
  it('is nothing for a person without gaps, and for the gaps of someone else', () => {
    expect(chipFor([], 'e1')).toBeNull();
    expect(chipFor([gap('e2', 'block', 'x')], 'e1')).toBeNull();
  });
});

describe('the lines of the banner', () => {
  it('lists the blocking reasons first, each once, then the warnings', () => {
    const gaps = [gap('e2', 'warn', 'W1'), gap('e1', 'block', 'B1'), gap('e3', 'block', 'B1'), gap('e3', 'warn', 'W2')];
    expect(gapLines(gaps)).toEqual({ blocks: ['B1'], warns: ['W1', 'W2'] });
  });
});

describe('the assignee picker options', () => {
  const people = [{ id: 'e1', fullName: 'Ali Hassan' }, { id: 'e2', fullName: 'Mona Adel', label: 'Mona Adel · Electrician' }, { id: 'e3', fullName: 'Sara Nabil' }];
  const check = { day: '2026-12-10', people: [
    { employeeId: 'e1', level: 'block' as const, messages: ["Ali Hassan can't be put on this job. Hot work needs a valid Electrical licence: none recorded."] },
    { employeeId: 'e2', level: 'warn' as const, messages: ['Mona Adel has no valid First aid for this job: ended on 3 Dec 2026.'] },
    { employeeId: 'e3', level: null, messages: [] },
  ] };
  it('disables the blocked person and shows the reason', () => {
    const o = pickerOptions(people, check);
    expect(o[0]).toEqual({ value: 'e1', label: 'Ali Hassan', disabled: true, description: "Ali Hassan can't be put on this job. Hot work needs a valid Electrical licence: none recorded." });
  });
  it('keeps a person who only warns enabled, with the message, and a clear person plain', () => {
    const o = pickerOptions(people, check);
    expect(o[1]).toEqual({ value: 'e2', label: 'Mona Adel · Electrician', disabled: false, description: 'Mona Adel has no valid First aid for this job: ended on 3 Dec 2026.' });
    expect(o[2]).toEqual({ value: 'e3', label: 'Sara Nabil', disabled: false, description: undefined });
  });
  it('leaves everyone plain without an answer, and never disables someone already chosen', () => {
    expect(pickerOptions(people, null).every((o) => !o.disabled && o.description === undefined)).toBe(true);
    expect(pickerOptions(people, check, ['e1'])[0].disabled).toBe(false);
  });
  it('says "not checked" for people the answer does not cover (past the first 100), never a blank that reads as qualified', () => {
    const firstTwo = { day: check.day, people: check.people.slice(0, 2) };
    expect(pickerOptions(people, firstTwo, [], 'Not checked')[2]).toEqual({ value: 'e3', label: 'Sara Nabil', disabled: false, description: 'Not checked' });
    expect(pickerOptions(people, check, [], 'Not checked')[2].description).toBeUndefined();
    expect(pickerOptions(people, null, [], 'Not checked')[2].description).toBeUndefined();
  });
});

describe('the permit holder', () => {
  it('must be picked for a type that lists qualifications', () => {
    expect(holderMustBePicked({ qualificationIds: ['id'] })).toBe(true);
    expect(holderMustBePicked({ qualificationIds: [] })).toBe(false);
    expect(holderMustBePicked({ qualificationIds: null })).toBe(false);
    expect(holderMustBePicked(undefined)).toBe(false);
    expect(holderMustBePicked({})).toBe(false);
  });
  it('is blocked only when a qualified type has neither a person nor a company', () => {
    const type = { qualificationIds: ['id'] };
    expect(holderBlocked(type, { holderEmployeeId: null, holderCompanyId: null })).toBe(true);
    expect(holderBlocked(type, { holderEmployeeId: 'e1', holderCompanyId: null })).toBe(false);
    expect(holderBlocked(type, { holderEmployeeId: null, holderCompanyId: 'c1' })).toBe(false);
    expect(holderBlocked({ qualificationIds: [] }, { holderEmployeeId: null, holderCompanyId: null })).toBe(false);
  });
});

describe("the work order's own list", () => {
  // 'm' is also needed by a permit type (shown as a permit-type row), 'x' is inactive (not shown at all): the stored list holds both.
  const own = ['m', 'b', 'x'];
  it('keeps a masked id and an inactive id when one is added', () => {
    expect(listAfterAdd(own, 'd')).toEqual(['m', 'b', 'x', 'd']);
    expect(listAfterAdd(own, 'b')).toEqual(['m', 'b', 'x']);
  });
  it('keeps them when another is removed', () => {
    expect(listAfterRemove(own, 'b')).toEqual(['m', 'x']);
  });
  it('does not change the stored list it was given', () => {
    listAfterAdd(own, 'd'); listAfterRemove(own, 'b');
    expect(own).toEqual(['m', 'b', 'x']);
  });
});

describe("adding a team's members to the form", () => {
  const options = [{ value: 'e1', disabled: false }, { value: 'e2', disabled: true }, { value: 'e4', disabled: false }];
  it('adds the members the picker offers and can use, and says how many were left off', () => {
    expect(teamMembersToAdd(['e1', 'e2', 'e3', 'e4'], options, ['e4'])).toEqual({ add: ['e1'], blocked: ['e2'], eligible: 3 });
  });
});

describe('what a save answers', () => {
  it('reads the qualification warnings, and nothing else', () => {
    expect(savedWarnings({ id: 'x', qualificationWarnings: ['A.', '', 'B.'] }, 'qualificationWarnings')).toEqual(['A.', 'B.']);
    expect(savedWarnings({ id: 'x' }, 'qualificationWarnings')).toEqual([]);
    expect(savedWarnings(null, 'qualificationWarnings')).toEqual([]);
  });
});
