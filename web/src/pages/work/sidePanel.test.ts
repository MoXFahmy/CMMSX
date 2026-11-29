import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { P } from '@/auth/AuthContext';
import { nextAction, rowClickOpensPanel, rowDensity, setRowDensity } from './sidePanel';

/** A browser's storage, for tests that run without one. */
function memoryStorage(): Storage {
  const m = new Map<string, string>();
  return {
    get length() { return m.size; }, clear: () => m.clear(), key: (i) => [...m.keys()][i] ?? null,
    getItem: (k) => m.get(k) ?? null, setItem: (k, v) => { m.set(k, String(v)); }, removeItem: (k) => { m.delete(k); },
  };
}

beforeEach(() => vi.stubGlobal('localStorage', memoryStorage()));
afterEach(() => vi.unstubAllGlobals());

const all = () => true;
const none = () => false;
const only = (...perms: string[]) => (p: string) => perms.includes(p);

describe('rowClickOpensPanel', () => {
  it('opens the side panel from 1200 px wide; below that a row click opens the full page', () => {
    expect(rowClickOpensPanel(1199)).toBe(false);
    expect(rowClickOpensPanel(1200)).toBe(true);
    expect(rowClickOpensPanel(1600)).toBe(true);
  });
});

describe('nextAction', () => {
  it('asks to assign an unassigned open work order when the viewer can edit work orders', () => {
    expect(nextAction({ status: 'Open', assignees: [] }, only(P.woEdit, P.woExecute))).toBe('assign');
    expect(nextAction({ status: 'Open', assignees: [] }, only(P.woEdit))).toBe('assign');
  });
  it('starts an assigned open or held work order when the viewer can execute', () => {
    expect(nextAction({ status: 'Open', assignees: ['Omar Khaled'] }, only(P.woExecute))).toBe('start');
    expect(nextAction({ status: 'OnHold', assignees: ['Omar Khaled'] }, only(P.woExecute))).toBe('start');
    // Unassigned but no edit permission: starting is still the viewer's next step.
    expect(nextAction({ status: 'Open', assignees: [] }, only(P.woExecute))).toBe('start');
  });
  it('completes work in progress when the viewer can execute', () => {
    expect(nextAction({ status: 'InProgress', assignees: ['Omar Khaled'] }, all)).toBe('complete');
  });
  it('only opens the work order without the permissions', () => {
    for (const status of ['Open', 'InProgress', 'OnHold'] as const) {
      expect(nextAction({ status, assignees: [] }, none)).toBe('open');
      expect(nextAction({ status, assignees: ['Omar Khaled'] }, none)).toBe('open');
    }
    expect(nextAction({ status: 'InProgress', assignees: ['Omar Khaled'] }, only(P.woEdit))).toBe('open');
  });
  it('only opens finished work, whatever the permissions', () => {
    for (const status of ['Completed', 'Closed', 'Cancelled'] as const) {
      expect(nextAction({ status, assignees: [] }, all)).toBe('open');
      expect(nextAction({ status, assignees: ['Omar Khaled'] }, all)).toBe('open');
    }
  });
});

describe('row density', () => {
  it('is comfortable by default', () => { expect(rowDensity()).toBe('comfortable'); });
  it('remembers the choice on this device', () => {
    setRowDensity('compact');
    expect(rowDensity()).toBe('compact');
    expect(localStorage.getItem('cmx.list.density')).toBe('compact');
    setRowDensity('comfortable');
    expect(rowDensity()).toBe('comfortable');
  });
  it('ignores an unknown stored value', () => {
    localStorage.setItem('cmx.list.density', 'huge');
    expect(rowDensity()).toBe('comfortable');
  });
  it('survives storage that throws', () => {
    const broken = { getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); }, removeItem() { throw new Error('denied'); } };
    vi.stubGlobal('localStorage', broken);
    expect(rowDensity()).toBe('comfortable');
    expect(() => setRowDensity('compact')).not.toThrow();
  });
});
