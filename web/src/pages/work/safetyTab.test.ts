import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderSeeded } from '@/test/render';
import type { SafetyIsolation, WorkOrderDetail, WorkOrderSafety, WorkOrderStep } from '@/api/types';
import { addWarns, blockLines, canRemove, duplicateSteps, firstContractor, heldReason, lockState, movedOnHold, needsSignOff, nextLockAction, permitRequestBody, permitTypeOptions, whyBlocked } from './safetyTab';
import { GatedButton, SafetyTab, SafetyTabFailed } from './SafetyPanel';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');
const at = (tree: unknown, path: string): unknown => path.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);

const row = (over: Partial<SafetyIsolation> = {}): SafetyIsolation => ({
  id: 'r1', isolationPointId: 'p1', sequence: 1, source: 'Asset', code: 'IP-001', where: 'Main breaker', energyType: 'Electrical', lockType: 'BreakerLock', verifyMethod: 'VoltageTest',
  lockNumber: null, appliedAt: null, appliedByName: null, verifiedAt: null, verifiedByName: null, removedAt: null, removedByName: null, signedOffAt: null, signedOffByName: null,
  sharedWith: [], rowVersion: 'AAAA', ...over,
});
const T = '2026-12-05T08:00:00Z';

describe('a lock\'s state and its next move (0.40.0)', () => {
  it('goes planned, on, checked, removed, signed off', () => {
    expect(lockState(row())).toBe('planned');
    expect(lockState(row({ appliedAt: T }))).toBe('on');
    expect(lockState(row({ appliedAt: T, verifiedAt: T }))).toBe('checked');
    expect(lockState(row({ appliedAt: T, verifiedAt: T, removedAt: T }))).toBe('removed');
    expect(lockState(row({ appliedAt: T, verifiedAt: T, removedAt: T, signedOffAt: T }))).toBe('signedOff');
  });
  it('offers apply, then check, then removal; nothing after (the sign-off is for all removed locks at once)', () => {
    expect(nextLockAction(row())).toBe('apply');
    expect(nextLockAction(row({ appliedAt: T }))).toBe('verify');
    expect(nextLockAction(row({ appliedAt: T, verifiedAt: T }))).toBe('remove');
    expect(nextLockAction(row({ appliedAt: T, verifiedAt: T, removedAt: T }))).toBeNull();
    expect(nextLockAction(row({ appliedAt: T, verifiedAt: T, removedAt: T, signedOffAt: T }))).toBeNull();
  });
  it('offers removal while a lock is on, checked or not (a removal without a check stays allowed), never before it is on or after it came off', () => {
    expect(canRemove(row())).toBe(false);
    expect(canRemove(row({ appliedAt: T }))).toBe(true);
    expect(canRemove(row({ appliedAt: T, verifiedAt: T }))).toBe(true);
    expect(canRemove(row({ appliedAt: T, verifiedAt: T, removedAt: T }))).toBe(false);
    expect(canRemove(row({ appliedAt: T, verifiedAt: T, removedAt: T, signedOffAt: T }))).toBe(false);
  });
  it('waits for the sign-off until no lock is still on, as the phone does', () => {
    const off = row({ appliedAt: T, verifiedAt: T, removedAt: T });
    expect(needsSignOff([off, row({ id: 'r2', appliedAt: T })])).toBe(false);
    expect(needsSignOff([off, row({ id: 'r2', appliedAt: T, verifiedAt: T })])).toBe(false);
    expect(needsSignOff([off, row({ id: 'r2' })])).toBe(true);
  });
  it('wants a sign-off while any removed lock is unsigned', () => {
    expect(needsSignOff([])).toBe(false);
    expect(needsSignOff([row({ appliedAt: T, verifiedAt: T })])).toBe(false);
    expect(needsSignOff([row({ appliedAt: T, verifiedAt: T, removedAt: T, signedOffAt: T })])).toBe(false);
    expect(needsSignOff([row({ appliedAt: T, verifiedAt: T, removedAt: T, signedOffAt: T }), row({ id: 'r2', appliedAt: T, verifiedAt: T, removedAt: T })])).toBe(true);
  });
});

describe('adding to running work (B2)', () => {
  it('warns for a permit type or a point on work in progress, never for a hazard', () => {
    expect(addWarns({ status: 'InProgress' }, 'permitType')).toBe(true);
    expect(addWarns({ status: 'InProgress' }, 'isolationPoint')).toBe(true);
    expect(addWarns({ status: 'InProgress' }, 'hazard')).toBe(false);
    expect(addWarns({ status: 'Open' }, 'permitType')).toBe(false);
    expect(addWarns({ status: 'OnHold' }, 'isolationPoint')).toBe(false);
  });
});

describe('the permit request\'s holder', () => {
  it('sends the holder employee with the request, and blanks as nothing', () => {
    expect(permitRequestBody({ permitTypeId: 't1', description: ' Weld the rail ', holderEmployeeId: 'e1', holderCompanyId: null, holderName: ' Ahmed Welder ', holderPhone: ' ' })).toEqual({
      permitTypeId: 't1', description: 'Weld the rail', holderEmployeeId: 'e1', holderCompanyId: null, holderName: 'Ahmed Welder', holderPhone: null,
    });
    expect(permitRequestBody({ permitTypeId: 't1', description: '', holderEmployeeId: null, holderCompanyId: 'c1', holderName: 'Delta Electric', holderPhone: '0100' })).toEqual({
      permitTypeId: 't1', description: null, holderEmployeeId: null, holderCompanyId: 'c1', holderName: 'Delta Electric', holderPhone: '0100',
    });
  });
  it('keeps the required type in the list when it has since been made inactive', () => {
    const active = [{ id: 't1', code: 'HOT', name: 'Hot work', nameAr: null }];
    expect(permitTypeOptions(active, 't1', 'HOT · Hot work')).toEqual([{ value: 't1', label: 'HOT · Hot work' }]);
    expect(permitTypeOptions(active, 't9', 'CSE · Confined space entry')).toEqual([{ value: 't1', label: 'HOT · Hot work' }, { value: 't9', label: 'CSE · Confined space entry' }]);
    expect(permitTypeOptions(active, undefined, undefined)).toEqual([{ value: 't1', label: 'HOT · Hot work' }]);
  });
  it('is the first contractor company of the work order', () => {
    expect(firstContractor({ contractors: [] })).toBeNull();
    expect(firstContractor({ contractors: [{ supplierId: 'c1', companyName: 'Delta Electric' }, { supplierId: 'c2', companyName: 'Other' }] } as WorkOrderDetail)).toEqual({ companyId: 'c1', name: 'Delta Electric' });
  });
});

const step = (over: Partial<WorkOrderStep>): WorkOrderStep => ({
  id: 's1', sequence: 1, description: 'Isolate the pump', isDone: false, type: 'Check', photoRequired: false, beforeStart: true, followUpKind: 'Default', photos: [], ...over,
} as WorkOrderStep);
const detail = (over: Partial<WorkOrderDetail> = {}): WorkOrderDetail => ({
  id: 'w1', status: 'Open', siteId: 's1', assetId: 'a1', contractors: [], tasks: [], assets: [],
  safety: { gate: { reasons: ['This work can\'t start until its permit is issued: Hot work: no permit requested.'], completeReasons: ['This work needs its permit before it can be completed: Hot work.'] }, openItems: 2, siteLocked: false },
  ...over,
} as unknown as WorkOrderDetail);

describe('why a move is blocked', () => {
  it('lists the gate\'s reasons and the open safety steps for a start, one line each', () => {
    const lines = blockLines(detail({ tasks: [step({}), step({ id: 's2', answer: 'Ok' }), step({ id: 's3', beforeStart: false })] }), 'InProgress', tEn);
    expect(lines).toEqual(['This work can\'t start until its permit is issued: Hot work: no permit requested.', 'Safety step to answer first: Isolate the pump']);
  });
  it('lists the completion reasons for a completion', () => {
    expect(blockLines(detail(), 'Completed', tEn)).toEqual(['This work needs its permit before it can be completed: Hot work.']);
  });
  it('blocks nothing else: a reopen goes through (it may land On hold) and other moves are free', () => {
    expect(blockLines(detail({ status: 'Completed' }), 'InProgress', tEn)).toEqual([]);
    expect(blockLines(detail(), 'OnHold', tEn)).toEqual([]);
  });
});

describe('the Safety tab\'s "why blocked"', () => {
  const gate = { reasons: ['Start reason.'], completeReasons: ['Completion reason.'] };
  it('gives the start reasons on work that can start, and the completion reasons under their own title on running work', () => {
    expect(whyBlocked('Open', gate)).toEqual({ title: 'safety.wo.whyBlocked', lines: ['Start reason.'] });
    expect(whyBlocked('OnHold', gate)).toEqual({ title: 'safety.wo.whyBlocked', lines: ['Start reason.'] });
    expect(whyBlocked('InProgress', gate)).toEqual({ title: 'safety.wo.beforeCompleting', lines: ['Completion reason.'] });
  });
  it('is hidden on finished work and when nothing blocks', () => {
    for (const s of ['Completed', 'Closed', 'Cancelled'] as const) expect(whyBlocked(s, gate)).toBeNull();
    expect(whyBlocked('Open', { reasons: [], completeReasons: ['Completion reason.'] })).toBeNull();
    expect(whyBlocked('InProgress', { reasons: ['Start reason.'], completeReasons: [] })).toBeNull();
  });
});

describe('a start the server put On hold (B1)', () => {
  it('is a move asked InProgress and answered OnHold', () => {
    expect(movedOnHold('InProgress', { status: 'OnHold' })).toBe(true);
    expect(movedOnHold('InProgress', { status: 'InProgress' })).toBe(false);
    expect(movedOnHold('OnHold', { status: 'OnHold' })).toBe(false);
    expect(movedOnHold('InProgress', undefined)).toBe(false);
  });
});

describe('the Start button when the gate says no', () => {
  const html = renderSeeded(createElement(GatedButton, { lines: blockLines(detail(), 'InProgress', tEn), onClick: () => undefined, children: 'Start work' }), []);
  it('is disabled and carries the reasons for a reader of the page', () => {
    expect(html).toMatch(/<button[^>]*disabled/);
    expect(html).toContain('This work can&#x27;t start until its permit is issued: Hot work: no permit requested.');
  });
  it('is a plain button with no reasons when nothing blocks', () => {
    const free = renderSeeded(createElement(GatedButton, { lines: [], onClick: () => undefined, children: 'Start work' }), []);
    expect(free).not.toMatch(/<button[^>]*disabled/);
  });
});

describe('the Safety tab', () => {
  const data: WorkOrderSafety = {
    hazards: [{ stepId: 'h1', hazardId: 'hz1', sequence: 1, code: 'ELEC', name: 'Electricity', description: 'Electricity: lock out first', answered: false }],
    requirements: [{ id: 'q1', permitTypeId: 't1', code: 'HOT', name: 'Hot work', source: 'Template',
      permits: [{ id: 'pm1', permitTypeId: 't1', number: 'PTW-00012', status: 'Requested', issuedAt: null, validTo: null, holderName: 'Delta Electric' }] },
    { id: 'q2', permitTypeId: 't2', code: 'ELEC', name: 'Electrical work', source: 'Template', permits: [] }],
    isolations: [row({ appliedAt: T, verifiedAt: T, removedAt: T, sharedWith: ['PTW-00015'] }), row({ id: 'r2', isolationPointId: 'p2', code: 'IP-002', where: 'Suction valve' })],
    planHasMore: true,
    gate: { reasons: ['This work can\'t start until its permit is issued: Hot work: PTW-00012 is requested, not issued.'], completeReasons: [] },
  };
  const show = (can: { canExec: boolean; canEdit: boolean; canManage: boolean }) => renderSeeded(
    createElement(SafetyTab, { w: detail({ status: 'InProgress' }), ...can, onChange: async () => undefined, onShowSteps: () => undefined }), [[['work-order-safety', 'w1'], data]]);

  it('shows a reader the permits, locks, hazards and the reasons, with no action', () => {
    const html = show({ canExec: false, canEdit: false, canManage: false });
    // (The work is in progress, so the start reasons are not shown: see "why blocked" below.)
    for (const text of ['Hot work', 'PTW-00012', 'Requested', 'IP-001', 'Main breaker', 'Suction valve', 'Electricity', 'PTW-00015 also relies on this point']) expect(html, text).toContain(text);
    for (const text of ['Request permit', 'Add from the plan', 'Put lock on', 'Sign off', 'Take lock off', 'Add a hazard', 'Suggest with AI']) expect(html, text).not.toContain(text);
    expect(html).not.toContain('aria-label="Delete"');
  });
  it('gives a person who carries out work the permit request and the lock moves', () => {
    const html = show({ canExec: true, canEdit: false, canManage: false });
    expect(html).toContain('Request permit');
    expect(html).toContain('Put lock on');
    expect(html).toContain('Sign off');
    expect(html).not.toContain('Add from the plan');
  });
  it('offers "Take lock off" beside "Check" while a lock is on and unchecked', () => {
    const on = { ...data, isolations: [row({ appliedAt: T })] };
    const html = renderSeeded(createElement(SafetyTab, { w: detail({ status: 'InProgress' }), canExec: true, canEdit: false, canManage: false, onChange: async () => undefined, onShowSteps: () => undefined }),
      [[['work-order-safety', 'w1'], on]]);
    expect(html).toMatch(/>Check</);
    expect(html).toContain('Take lock off');
  });
  it('shows no "why blocked" on finished work, and the completion reasons alone on running work', () => {
    const both = { ...data, gate: { reasons: ['Start reason.'], completeReasons: ['Completion reason.'] } };
    const at = (status: WorkOrderDetail['status']) => renderSeeded(createElement(SafetyTab, { w: detail({ status }), canExec: false, canEdit: false, canManage: false,
      onChange: async () => undefined, onShowSteps: () => undefined }), [[['work-order-safety', 'w1'], both]]);
    expect(at('Completed')).not.toContain('Start reason.');
    expect(at('Completed')).not.toContain('Completion reason.');
    expect(at('InProgress')).toContain('Before completing');
    expect(at('InProgress')).not.toContain('Start reason.');
    expect(at('Open')).toContain('Start reason.');
    expect(at('Open')).not.toContain('Completion reason.');
  });
  it('shows a loader while the safety is read, and the failure with a retry when it can\'t be read', () => {
    const loading = renderSeeded(createElement(SafetyTab, { w: detail(), canExec: false, canEdit: false, canManage: false, onChange: async () => undefined, onShowSteps: () => undefined }), []);
    expect(loading).toContain('mantine-Loader-root');
    const failed = renderSeeded(createElement(SafetyTabFailed, { message: 'Network down', onRetry: () => undefined }), []);
    expect(failed).toContain('Network down');
    expect(failed).toContain('Try again');
  });
  it('gives an editor "Add from the plan" and the pickers, and a manager the remove buttons', () => {
    const editor = show({ canExec: false, canEdit: true, canManage: false });
    expect(editor).toContain('Add from the plan');
    expect(editor).toContain('Add a hazard');
    expect(editor).not.toContain('aria-label="Delete"');
    expect(show({ canExec: false, canEdit: true, canManage: true })).toContain('aria-label="Delete"');
  });
});

describe('words of this screen (0.40.0)', () => {
  it('has the running-work warning, the reopen notice, the skipped notice and "Put on hold" in both languages', () => {
    for (const l of [en, ar]) {
      for (const k of ['safety.gate.addWarn', 'safety.gate.reopenedHeld', 'safety.gate.putOnHold', 'safety.gate.siteLocked', 'safety.gate.skipped_other']) expect(at(l, k), k).toBeTruthy();
    }
    expect(tEn('safety.gate.addWarn')).toBe('This puts the running work on hold until its permit and locks are in place.');
    expect(tEn('safety.gate.reopenedHeld')).toBe('Reopened and put on hold');
    expect(tEn('safety.gate.putOnHold')).toBe('Put on hold');
    expect(tEn('safety.gate.skipped', { count: 2 })).toBe('2 isolation points of the plan are on another site and were left out.');
    expect(tAr('safety.gate.addWarn')).not.toBe(tEn('safety.gate.addWarn'));
  });
  it('says in Arabic what the server says: On hold is "معلّق", a suspended permit "موقوف", an approved one "معتمد"', () => {
    expect(tAr('woStatus.OnHold')).toBe('معلّق');
    expect(tAr('permitStatus.Suspended')).toBe('موقوف');
    expect(tAr('permitStatus.Approved')).toBe('معتمد');
    expect(tAr('safety.gate.putOnHold')).toBe('عُلّق');
    expect(tAr('safety.gate.addedHeld')).toBe('عُلّق العمل: أُضيف تصريح أو قفل أثناء تنفيذه.');
    expect(tAr('safety.gate.reopenedHeldWith', { items: 'X' })).toBe('أُعيد فتحه وعُلّق: X.');
    const v = { type: 'Hot work', number: 'PTW-00012', code: 'IP-001' };
    const server: [string, string][] = [
      ['permitNone', 'Hot work: لم يُطلب تصريح'], ['permitRequested', 'Hot work: التصريح PTW-00012 مطلوب ولم يُصدر'],
      ['permitApproved', 'Hot work: التصريح PTW-00012 معتمد ولم يُصدر'], ['permitSuspended', 'Hot work: التصريح PTW-00012 موقوف'],
      ['permitExpired', 'Hot work: انتهت صلاحية التصريح PTW-00012'], ['permitLate', 'Hot work: صدر التصريح PTW-00012 بعد وقت هذا البدء'],
      ['lockNotApplied', 'IP-001: لم يُركّب القفل'], ['lockNotChecked', 'IP-001: لم يُتحقق من القفل'], ['lockRemoved', 'IP-001: أُزيل القفل'],
    ];
    for (const [key, text] of server) {
      expect(tAr(`safety.gate.item.${key}`, v), key).toBe(text);
      expect(tAr(`tech.safety.gate.item.${key}`, v), `tech ${key}`).toBe(text);
    }
    for (const [key, text] of [['lockNeverApplied', 'IP-001: لم يُركّب القفل قط'], ['lockStillOn', 'IP-001: ما زال القفل مركّبًا'], ['lockNotSignedOff', 'IP-001: لم تُعتمد إزالة القفل']])
      expect(tAr(`tech.safety.gate.item.${key}`, v), key).toBe(text);
    expect(tAr('tech.safety.gate.startLocks', { items: 'X' })).toBe('لا يمكن بدء هذا العمل قبل تركيب أقفاله والتحقق منها: X.');
    expect(tAr('tech.safety.gate.completeLocks', { items: 'X' })).toBe('يجب تركيب كل قفل والتحقق منه ثم إزالته واعتماد إزالته قبل إكمال العمل: X.');
    expect(tEn('safety.wo.beforeCompleting')).toBe('Before completing');
    expect(tAr('safety.wo.beforeCompleting')).not.toBe('Before completing');
  });
});

describe('a bulk "put on hold" reason in the reader\'s language', () => {
  const reopened = 'Reopened and put on hold: Hot work: no permit requested; Electrical work: PTW-00012 is approved, not issued; IP-001: not checked.';
  it('keeps what it cannot match as sent', () => {
    expect(heldReason(tEn, 'Something else the server said.')).toBe('Something else the server said.');
  });
  it('translates the reopen sentence and each of its items', () => {
    expect(heldReason(tEn, reopened)).toBe(reopened);
    const arabic = heldReason(tAr, reopened);
    expect(arabic).not.toContain('Reopened and put on hold');
    expect(arabic).not.toContain('no permit requested');
    for (const kept of ['Hot work', 'PTW-00012', 'IP-001']) expect(arabic).toContain(kept);
  });
  it('keeps the note a reopen came with in front', () => {
    expect(heldReason(tEn, `Refused by Rana: Still flickers ${reopened}`)).toBe(`Refused by Rana: Still flickers ${reopened}`);
    expect(heldReason(tAr, `Refused by Rana: Still flickers ${reopened}`)).toContain('Refused by Rana: Still flickers');
  });
  it('translates the sentence of rows added to running work', () => {
    const added = 'Put on hold: a permit or lock was added while the work was in progress.';
    expect(heldReason(tEn, added)).toBe(added);
    expect(heldReason(tAr, added)).not.toBe(added);
  });
});

describe('a duplicate of a work order (0.40.0)', () => {
  it('leaves out the source\'s hazard steps: the plan adds them once', () => {
    const steps = [step({ id: 'a', sequence: 2, description: 'Tighten bolts', beforeStart: false }), step({ id: 'h', sequence: 1, description: 'Electricity: lock out', hazardId: 'hz1' }),
      step({ id: 'b', sequence: 3, description: 'Test run', beforeStart: false })];
    expect(duplicateSteps(steps)).toEqual(['Tighten bolts', 'Test run']);
  });
});
