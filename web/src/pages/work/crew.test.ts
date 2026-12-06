import { describe, expect, it } from 'vitest';
import { crewBody, crewPeople, crewRowErrors } from './crew';

const assignees = [{ employeeId: 'e1', fullName: 'Ali Hassan' }, { employeeId: 'e2', fullName: 'Sara Adel' }] as never;

describe('the crew people', () => {
  it('lists the assignees first, then the team members the lookup names, each once', () => {
    const names = new Map([['e2', 'Sara Adel'], ['e3', 'Mona Adel']]);
    expect(crewPeople({ assignees }, ['e3', 'e2'], names)).toEqual([{ id: 'e1', name: 'Ali Hassan' }, { id: 'e2', name: 'Sara Adel' }, { id: 'e3', name: 'Mona Adel' }]);
  });
  it('leaves out a team member nobody can name, never showing an id', () => {
    const list = crewPeople({ assignees }, ['9f1c0000-0000-0000-0000-000000000000'], new Map());
    expect(list.map((p) => p.id)).toEqual(['e1', 'e2']);
  });
});

describe('the crew hours body', () => {
  it('sends the date, the hours and one row per person ticked', () => {
    expect(crewBody({ workDate: new Date(2026, 11, 6), hours: 8, overtimeHours: '', notes: ' shift ', rows: ['e1', 'e2'] }))
      .toEqual({ workDate: '2026-12-06', hours: 8, overtimeHours: 0, notes: 'shift', rows: [{ employeeId: 'e1' }, { employeeId: 'e2' }] });
  });
  it('sends no notes when blank', () => {
    expect(crewBody({ workDate: null, hours: 1, overtimeHours: 0, notes: '  ', rows: [] }).notes).toBeNull();
  });
});

describe('a person\'s own crew hours', () => {
  const base = { workDate: new Date(2026, 11, 6), hours: 8 as number | '', overtimeHours: 0 as number | '', notes: '', rows: ['e1', 'e2', 'e3'] };
  it('sends a row\'s own hours only when they differ from the shared ones; the others send only who they are', () => {
    const body = crewBody({ ...base, own: { e1: { hours: 4, overtimeHours: '' }, e2: { hours: 8, overtimeHours: '' }, e3: { hours: '', overtimeHours: 2 } } });
    expect(body.rows).toEqual([{ employeeId: 'e1', hours: 4 }, { employeeId: 'e2' }, { employeeId: 'e3', overtimeHours: 2 }]);
    expect(body.hours).toBe(8);
  });
  it('sends zero as a value of its own (someone who did not work that day)', () => {
    expect(crewBody({ ...base, own: { e2: { hours: 0, overtimeHours: '' } } }).rows[1]).toEqual({ employeeId: 'e2', hours: 0 });
  });
  it('leaves out people who are not ticked, even with hours typed', () => {
    expect(crewBody({ ...base, rows: ['e1'], own: { e2: { hours: 3, overtimeHours: '' } } }).rows).toEqual([{ employeeId: 'e1' }]);
  });
  it('puts a row\'s refusal on that person\'s row, by the order the rows were sent', () => {
    expect(crewRowErrors({ 'rows[1].hours': 'Enter the hours.', hours: 'Enter the hours.', rows: 'Tick someone.' }, ['e1', 'e3']))
      .toEqual({ 'own.e3.hours': 'Enter the hours.' });
    expect(crewRowErrors({ 'rows[5].hours': 'x' }, ['e1'])).toEqual({});
  });
});
