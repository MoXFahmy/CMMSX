import { describe, expect, it, vi } from 'vitest';
import {
  actionLabel, endsOnWarning, exportReliance, filterClients, formatBytes, isGatewayTimeout, needsNewEnd, planBody, planProblem, purgeCommand, copyText, seatCell, sortClients, stateChip, stateLabel, stateTone, tomorrowText,
  type PlanValues, emptyPlan,
  type ClientRow, type ClientState,
} from './clients';
import { OperatorApiError } from './api';

const row = (over: Partial<ClientRow>): ClientRow => ({
  id: 'id', name: 'Acme', slug: 'acme', kind: 'Paid', state: 'Active', endsOn: null, office: 1, officeLimit: null, technicians: 0, technicianLimit: null,
  requesters: 0, overLimit: false, activePeople30: null, lastSignInAt: null, storageBytes: null, workOrders30: null, aiActionsMonth: null, aiCostMonth: null,
  usageDay: null, setup: false, ...over,
});

describe('client states (0.29.4)', () => {
  it('labels each state in words', () => {
    expect(stateLabel('Active')).toBe('Active');
    expect(stateLabel('EndingSoon')).toBe('Ending soon');
    expect(stateLabel('ReadOnly')).toBe('Read-only');
    expect(stateLabel('Suspended')).toBe('Suspended');
    expect(stateLabel('DueForDeletion')).toBe('Due for deletion');
  });

  it('gives each state its Control Room tone: green, yellow, orange, red, red', () => {
    expect(stateTone('Active')).toBe('done');
    expect(stateTone('EndingSoon')).toBe('caution');
    expect(stateTone('ReadOnly')).toBe('warning');
    expect(stateTone('Suspended')).toBe('stopped');
    expect(stateTone('DueForDeletion')).toBe('stopped');
    expect(stateChip('ReadOnly')).toEqual({ label: 'Read-only', tone: 'warning' });
  });
});

describe('client filters', () => {
  const rows = [
    row({ id: 'a', state: 'Active' }),
    row({ id: 'b', state: 'EndingSoon' }),
    row({ id: 'c', state: 'ReadOnly', overLimit: true }),
    row({ id: 'd', state: 'Suspended' }),
    row({ id: 'e', state: 'DueForDeletion', kind: 'Trial' }),
    row({ id: 'f', state: 'Active', kind: 'Trial', overLimit: true }),
    row({ id: 'g', state: 'Active', setup: true }),
  ];
  const ids = (f: Parameters<typeof filterClients>[1]) => filterClients(rows, f).map((r) => r.id);

  it('all keeps everyone', () => expect(ids('all')).toEqual(['a', 'b', 'c', 'd', 'e', 'f', 'g']));
  it('ending is Ending soon', () => expect(ids('ending')).toEqual(['b']));
  it('over is over a limit', () => expect(ids('over')).toEqual(['c', 'f']));
  it('readOnly is Read-only', () => expect(ids('readOnly')).toEqual(['c']));
  it('suspended is Suspended or Due for deletion', () => expect(ids('suspended')).toEqual(['d', 'e']));
  it('trials is kind Trial', () => expect(ids('trials')).toEqual(['e', 'f']));
  it('setup is the clients being set up from 4CSQL', () => expect(ids('setup')).toEqual(['g']));
});

describe('seat cells and sizes', () => {
  it('shows used / limit, or just used without a limit', () => {
    expect(seatCell(4, 5)).toBe('4 / 5');
    expect(seatCell(4, null)).toBe('4');
    expect(seatCell(0, 0)).toBe('0 / 0');
  });

  it('formats bytes', () => {
    expect(formatBytes(0)).toBe('0 B');
    expect(formatBytes(512)).toBe('512 B');
    expect(formatBytes(1536)).toBe('1.5 KB');
    expect(formatBytes(5 * 1024 * 1024)).toBe('5 MB');
    expect(formatBytes(3.25 * 1024 ** 3)).toBe('3.3 GB');
    expect(formatBytes(null)).toBe('—');
  });
});

describe('sorting the list', () => {
  const rows = [row({ id: 'a', name: 'beta', office: 3, storageBytes: null }), row({ id: 'b', name: 'Alpha', office: 9, storageBytes: 10 }), row({ id: 'c', name: 'gamma', office: 1, storageBytes: 5 })];
  const order = (key: Parameters<typeof sortClients>[1], dir: 'asc' | 'desc') => sortClients(rows, key, dir).map((r) => r.id);
  it('sorts names without regard to case', () => expect(order('name', 'asc')).toEqual(['b', 'a', 'c']));
  it('sorts numbers, either way', () => { expect(order('office', 'asc')).toEqual(['c', 'a', 'b']); expect(order('office', 'desc')).toEqual(['b', 'a', 'c']); });
  it('puts missing figures last whichever way', () => { expect(order('storageBytes', 'asc')).toEqual(['c', 'b', 'a']); expect(order('storageBytes', 'desc')).toEqual(['b', 'c', 'a']); });
  it('sorts the State column by severity, not alphabetically', () => {
    const states: ClientState[] = ['Suspended', 'Active', 'DueForDeletion', 'ReadOnly', 'EndingSoon'];
    const byState = states.map((state) => row({ id: state, state }));
    expect(sortClients(byState, 'state', 'asc').map((r) => r.id)).toEqual(['Active', 'EndingSoon', 'ReadOnly', 'Suspended', 'DueForDeletion']);
    expect(sortClients(byState, 'state', 'desc').map((r) => r.id)).toEqual(['DueForDeletion', 'Suspended', 'ReadOnly', 'EndingSoon', 'Active']);
  });
  it('does not change the rows it was given', () => { const before = rows.map((r) => r.id); sortClients(rows, 'name', 'desc'); expect(rows.map((r) => r.id)).toEqual(before); });
});

describe('reactivating and deleting', () => {
  it('needs a new end date or "No end" once Ends on has passed (today counts as passed)', () => {
    expect(needsNewEnd('2026-03-01', '2026-03-02')).toBe(true);
    expect(needsNewEnd('2026-03-02', '2026-03-02')).toBe(true);
    expect(needsNewEnd('2026-03-03', '2026-03-02')).toBe(false);
    expect(needsNewEnd(null, '2026-03-02')).toBe(false);
  });

  it('offers tomorrow as the earliest new end date, since today counts as passed', () => {
    expect(tomorrowText(new Date(2026, 2, 2))).toBe('2026-03-03');
    expect(tomorrowText(new Date(2026, 1, 28))).toBe('2026-03-01');
    expect(tomorrowText(new Date(2026, 11, 31))).toBe('2027-01-01');
  });

  it('copies text when the clipboard allows it, and says false when it is missing or refuses', async () => {
    try {
      const write = vi.fn().mockResolvedValue(undefined);
      vi.stubGlobal('navigator', { clipboard: { writeText: write } });
      expect(await copyText('cmd')).toBe(true);
      expect(write).toHaveBeenCalledWith('cmd');
      vi.stubGlobal('navigator', { clipboard: { writeText: vi.fn().mockRejectedValue(new Error('denied')) } });
      expect(await copyText('cmd')).toBe(false);
      vi.stubGlobal('navigator', {});
      expect(await copyText('cmd')).toBe(false);
    } finally { vi.unstubAllGlobals(); }
  });

  it('asks before an Ends on that is today or earlier takes effect, and says what it does', () => {
    const c = { name: 'Acme Ltd', endsOn: '2027-03-01', suspendedManually: false, kind: 'Paid' as const };
    const plan = (endsOn: string): PlanValues => ({ ...emptyPlan(), endsOn });
    // Today or up to 13 days ago: read-only now (nobody is signed out).
    expect(endsOnWarning(c, plan('2026-03-10'), '2026-03-10')).toBe('This makes Acme Ltd read-only now: people can view and export, but nothing can be changed. Save anyway?');
    expect(endsOnWarning(c, plan('2026-02-25'), '2026-03-10')).toMatch(/read-only now/);
    // 14 days or more ago: suspended now, everyone signed out.
    expect(endsOnWarning(c, plan('2026-02-24'), '2026-03-10')).toBe('This suspends Acme Ltd now and signs everyone out. Save anyway?');
    // A future date, no end, or the value already saved: nothing to ask.
    expect(endsOnWarning(c, plan('2026-03-11'), '2026-03-10')).toBeNull();
    expect(endsOnWarning(c, plan(''), '2026-03-10')).toBeNull();
    expect(endsOnWarning({ ...c, endsOn: '2026-03-01' }, plan('2026-03-01'), '2026-03-10')).toBeNull();
    // A manual suspension holds whatever the dates say, and an internal client is never stopped by dates.
    expect(endsOnWarning({ ...c, suspendedManually: true }, plan('2026-03-10'), '2026-03-10')).toBeNull();
    expect(endsOnWarning(c, { ...plan('2026-03-10'), kind: 'Internal' }, '2026-03-10')).toBeNull();
  });

  it('says whether the export a deletion relies on was downloaded', () => {
    const now = Date.parse('2026-03-10T00:00:00Z');
    const e = (over: object) => ({ id: 'e', requestedAt: '2026-03-01T00:00:00Z', requestedBy: 'CWorks', status: 'Ready' as const, size: 10, readyAt: '2026-03-01T00:30:00Z', expiresAt: '2026-03-08T00:30:00Z', downloadedAt: null, ...over });
    expect(exportReliance(e({ downloadedAt: '2026-03-02T09:00:00Z' }), now)).toBe('Downloaded on 2 Mar 2026');
    expect(exportReliance(e({ downloadedAt: '2026-03-02T09:00:00Z', status: 'Expired' }), now)).toBe('Downloaded on 2 Mar 2026');
    expect(exportReliance(e({ status: 'Expired' }), now)).toBe('Not downloaded — the file has expired');
    expect(exportReliance(e({}), now)).toBe('Not downloaded — the file has expired'); // Ready, but past its date
    expect(exportReliance(e({ expiresAt: '2026-03-12T00:30:00Z' }), now)).toBe('Not downloaded yet, available until 12 Mar 2026');
  });

  it('writes the Ireland purge command with the client id', () => {
    expect(purgeCommand('0193f1c2-7d4e')).toBe('deploy/aws/dr-purge-org.sh 0193f1c2-7d4e');
  });

  it('recognises a timed-out delete (a gateway timeout or no answer) but not a refusal', () => {
    expect(isGatewayTimeout(new OperatorApiError(504, 'x'))).toBe(true);
    expect(isGatewayTimeout(new OperatorApiError(502, 'x'))).toBe(true);
    expect(isGatewayTimeout(new OperatorApiError(0, 'No connection.'))).toBe(true);
    expect(isGatewayTimeout(new OperatorApiError(409, 'x'))).toBe(false);
    expect(isGatewayTimeout(new Error('boom'))).toBe(false);
  });
});

it('keeps the state names in step with the server', () => {
  const all: ClientState[] = ['Active', 'EndingSoon', 'ReadOnly', 'Suspended', 'DueForDeletion'];
  expect(all.map(stateLabel)).toHaveLength(5);
});

describe('the plan form', () => {
  const plan = (over: Partial<PlanValues> = {}): PlanValues => ({ kind: 'Paid', officeUserLimit: '', technicianLimit: '', startsOn: '', endsOn: '', notes: '', ...over });

  it('sends empty limits, dates and notes as none', () => {
    expect(planBody(plan())).toEqual({ kind: 'Paid', officeUserLimit: null, technicianLimit: null, startsOn: null, endsOn: null, notes: null });
    expect(planBody(plan({ officeUserLimit: 5, technicianLimit: 0, startsOn: '2026-01-01', endsOn: '2026-12-31', notes: ' PO 12 ' })))
      .toEqual({ kind: 'Paid', officeUserLimit: 5, technicianLimit: 0, startsOn: '2026-01-01', endsOn: '2026-12-31', notes: 'PO 12' });
  });

  it('checks what the server checks, before asking it', () => {
    expect(planProblem(plan())).toBeNull();
    expect(planProblem(plan({ kind: 'Trial' }))).toMatch(/end date/);
    expect(planProblem(plan({ kind: 'Trial', endsOn: '2026-02-01' }))).toBeNull();
    expect(planProblem(plan({ officeUserLimit: 0 }))).toMatch(/at least 1/);
    expect(planProblem(plan({ technicianLimit: -1 }))).toMatch(/negative/);
    expect(planProblem(plan({ startsOn: '2026-03-01', endsOn: '2026-02-01' }))).toMatch(/before Starts on/);
    expect(planProblem(plan({ notes: 'x'.repeat(2001) }))).toMatch(/2,000/);
  });
});

it('writes log actions in words', () => {
  expect(actionLabel('ClientSuspended')).toBe('Client suspended');
  expect(actionLabel('IrelandPurged')).toBe('Ireland purged');
  expect(actionLabel('PlanChanged')).toBe('Plan changed');
});
