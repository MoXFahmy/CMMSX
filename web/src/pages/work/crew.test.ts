import { describe, expect, it } from 'vitest';
import { crewBody, crewPeople } from './crew';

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
