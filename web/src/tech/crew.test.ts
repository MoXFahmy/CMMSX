import { describe, expect, it } from 'vitest';
import { crewChanges, crewRows, mayLogCrew, wholeCrew } from './crew';
import type { TechBundle, TechJob } from './types';

const job = (extra: Partial<TechJob> = {}): TechJob => ({ id: 'w1', number: 'WO-1', title: 'Pump', crew: [{ employeeId: 'e1', name: 'Ali' }, { employeeId: 'e2', name: 'Sara' }, { employeeId: 'e3', name: 'Omar' }],
  crewLeadId: 'e1', ...extra }) as TechJob;
const bundle = (employeeId: string, logForOthers = false, extra: Record<string, unknown> = {}) => ({ employeeId, can: { logForOthers, ...extra } }) as unknown as TechBundle;

describe('crewRows', () => {
  it('gives every crew member the same hours', () => {
    expect(crewRows(job(), 6, 1)).toEqual([
      { employeeId: 'e1', name: 'Ali', hours: 6, overtimeHours: 1 }, { employeeId: 'e2', name: 'Sara', hours: 6, overtimeHours: 1 }, { employeeId: 'e3', name: 'Omar', hours: 6, overtimeHours: 1 }]);
  });

  it('leaves out a member the bundle cannot name, and never shows an id', () => {
    const j = job({ crew: [{ employeeId: 'e1', name: 'Ali' }, { employeeId: 'e2', name: '' }, { employeeId: 'e3', name: '  ' },
      { employeeId: 'e4', name: '3f2b8c1e-9a4d-4c55-8f5a-0d2b6a1c9e77' }, { employeeId: 'e5', name: undefined as unknown as string }] });
    expect(crewRows(j, 1, 0).map((r) => r.employeeId)).toEqual(['e1']);
  });

  it('is empty for a job with no crew', () => {
    expect(crewRows(job({ crew: undefined }), 1, 0)).toEqual([]);
  });
});

describe('mayLogCrew', () => {
  it('is true for the lead without the log-for-others right', () => {
    expect(mayLogCrew(bundle('e1'), job())).toBe(true);
  });
  it('is false for a member who is not the lead', () => {
    expect(mayLogCrew(bundle('e2'), job())).toBe(false);
  });
  it('is true with the right, whoever leads', () => {
    expect(mayLogCrew(bundle('e2', true), job())).toBe(true);
    expect(mayLogCrew(bundle('e2', true), job({ crewLeadId: null }))).toBe(true);
  });
  it('is false for a job with no lead and no right, and without a bundle', () => {
    expect(mayLogCrew(bundle('e1'), job({ crewLeadId: null }))).toBe(false);
    expect(mayLogCrew(undefined, job())).toBe(false);
  });
  it('follows the server when it says the person cannot log for a crew', () => {
    expect(mayLogCrew(bundle('e1', false, { logCrew: false }), job())).toBe(false);
    expect(mayLogCrew(bundle('e1', false, { logCrew: true }), job())).toBe(true);
  });
});

describe('crewChanges: one labor.add for each person', () => {
  const rows = crewRows(job(), 6, 1);
  it('makes one payload per ticked person and names the others, not me', () => {
    const out = crewChanges(rows, new Set(['e1', 'e3']), { workDate: '2026-12-06', notes: 'Pump swap' }, 'e1');
    expect(out).toEqual([
      { workDate: '2026-12-06', hours: 6, overtimeHours: 1, notes: 'Pump swap' },
      { workDate: '2026-12-06', hours: 6, overtimeHours: 1, notes: 'Pump swap', employeeId: 'e3' }]);
  });
  it('sends an edited row with its own hours', () => {
    const edited = rows.map((r) => (r.employeeId === 'e2' ? { ...r, hours: 3, overtimeHours: 0 } : r));
    const out = crewChanges(edited, new Set(['e2']), { workDate: '2026-12-06', notes: null }, 'e1');
    expect(out).toEqual([{ workDate: '2026-12-06', hours: 3, overtimeHours: 0, notes: null, employeeId: 'e2' }]);
  });
  it('sends nothing for a person nobody ticked', () => {
    expect(crewChanges(rows, new Set(), { workDate: '2026-12-06', notes: null }, 'e1')).toEqual([]);
  });
});

describe('the whole-crew screen (R4-M12)', () => {
  it('ticks everyone, follows the shared hours until a row is edited, and sends one labor.add per ticked person', () => {
    const { rows, ticked, ok } = wholeCrew(job(), 6, 0, { e2: { hours: 3 } }, new Set(['e3']));
    expect(rows.map((r) => [r.employeeId, r.hours, r.overtimeHours])).toEqual([['e1', 6, 0], ['e2', 3, 0], ['e3', 6, 0]]);
    expect([...ticked]).toEqual(['e1', 'e2']);
    expect(ok).toBe(true);
    expect(crewChanges(rows, ticked, { workDate: '2026-12-06', notes: null }, 'e1')).toEqual([
      { workDate: '2026-12-06', hours: 6, overtimeHours: 0, notes: null },
      { workDate: '2026-12-06', hours: 3, overtimeHours: 0, notes: null, employeeId: 'e2' }]);
  });
  it('can\'t be saved with nobody ticked, or with a ticked row of no hours or more than a day', () => {
    expect(wholeCrew(job(), 6, 0, {}, new Set(['e1', 'e2', 'e3'])).ok).toBe(false);
    expect(wholeCrew(job(), 6, 0, { e2: { hours: '' } }, new Set()).ok).toBe(false);
    expect(wholeCrew(job(), 6, 0, { e2: { hours: 20, overtime: 5 } }, new Set()).ok).toBe(false);
    expect(wholeCrew(job(), 6, 0, { e2: { hours: 20, overtime: 5 } }, new Set(['e2'])).ok).toBe(true);
  });
  it('offers the whole crew to the lead without the log-for-others right, and not to a member', () => {
    expect(mayLogCrew(bundle('e1'), job())).toBe(true);
    expect(mayLogCrew(bundle('e2'), job())).toBe(false);
  });
});
