import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderHtml } from '@/test/render';
import type { BoardArea, PermitDetail, PermitTypeRow, WorkOrderSafety } from '@/api/types';
import { PermitPrintBody } from '@/print/PermitPrintPage';
import { answerBlocked, closeMissing, endsIn, gasTestBody, issueMissing, shownStatus, statusColor, type IssueForm } from './permits';
import { IssueBody, ReasonDialogBody } from './PermitDialogs';
import { AreaBlock } from './PermitBoardPage';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');
const at = (tree: unknown, path: string): unknown => path.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
const NOW = new Date('2026-12-05T10:00:00Z');
const plus = (minutes: number) => new Date(NOW.getTime() + minutes * 60_000).toISOString();

describe('what a permit shows (0.40.0)', () => {
  it('shows Expired for an Issued permit past its end, else its own status', () => {
    expect(shownStatus({ status: 'Issued', validTo: plus(-1) }, NOW)).toBe('Expired');
    expect(shownStatus({ status: 'Issued', validTo: NOW.toISOString() }, NOW)).toBe('Expired');
    expect(shownStatus({ status: 'Issued', validTo: plus(1) }, NOW)).toBe('Issued');
    expect(shownStatus({ status: 'Suspended', validTo: plus(-60) }, NOW)).toBe('Suspended');
    expect(shownStatus({ status: 'Closed', validTo: plus(-60) }, NOW)).toBe('Closed');
  });
  it('gives every status, Expired included, its own colour', () => {
    const all = ['Requested', 'Approved', 'Issued', 'Suspended', 'Closed', 'Cancelled', 'Expired'] as const;
    for (const s of all) expect(statusColor(s), s).toBeTruthy();
    expect(statusColor('Expired')).not.toBe(statusColor('Issued'));
  });
});

describe('ends in', () => {
  it('reads 1 h 20 min, 5 min and ended in English', () => {
    expect(endsIn(plus(80), NOW, tEn)).toBe('ends in 1 h 20 min');
    expect(endsIn(plus(5), NOW, tEn)).toBe('ends in 5 min');
    expect(endsIn(plus(120), NOW, tEn)).toBe('ends in 2 h');
    expect(endsIn(plus(-1), NOW, tEn)).toBe('ended');
    expect(endsIn(NOW.toISOString(), NOW, tEn)).toBe('ended');
  });
  it('reads the same in Arabic', () => {
    expect(endsIn(plus(80), NOW, tAr)).toBe('ينتهي بعد 1 س 20 د');
    expect(endsIn(plus(5), NOW, tAr)).toBe('ينتهي بعد 5 د');
    expect(endsIn(plus(-1), NOW, tAr)).toBe('انتهى');
  });
  it('rounds a part minute up while the permit is still valid', () => {
    expect(endsIn(new Date(NOW.getTime() + 30_000).toISOString(), NOW, tEn)).toBe('ends in 1 min');
  });
});

const type = (over: Partial<PermitTypeRow> = {}): PermitTypeRow => ({
  id: 't1', code: 'HOT', name: 'Hot work', nameAr: 'أعمال ساخنة', gasTestRequired: false, gasReadings: [], maxValidityHours: 8, needsApproval: true,
  questions: [{ text: 'Fire extinguisher at the work?', textAr: null }, { text: 'Fire watch during the work?', textAr: null }],
  extraSignatures: [{ name: 'Fire watch', nameAr: null }], isActive: true, sequence: 1, rowVersion: 'AAAA', ...over,
});
const form = (over: Partial<IssueForm> = {}): IssueForm => ({
  answers: ['Yes', 'NotApplicable'], readings: {}, recentTest: false, issuerSigned: true, receiverSigned: true, extraSigned: [true], extraNames: ['Mona'], ...over,
});

describe('what an Issue still needs', () => {
  it('needs nothing once everything is answered and signed', () => {
    expect(issueMissing(form(), type(), tEn)).toEqual([]);
  });
  it('names the missing receiver signature and an unanswered question', () => {
    const missing = issueMissing(form({ answers: ['Yes', null], receiverSigned: false }), type(), tEn);
    expect(missing.some((m) => m.includes('Fire watch during the work?'))).toBe(true);
    expect(missing.some((m) => m.includes('Receiver'))).toBe(true);
    expect(missing).toHaveLength(2);
  });
  it('names the issuer and an extra signature that lacks its name, in the reader\'s language', () => {
    const missing = issueMissing(form({ issuerSigned: false, extraSigned: [true], extraNames: [' '] }), type(), tAr);
    expect(missing.some((m) => m.includes(String(at(ar, 'permitSignatureRole.Issuer'))))).toBe(true);
    expect(missing.some((m) => m.includes('Fire watch'))).toBe(true);
  });
  it('asks for every reading when the type needs a gas test and none is on file', () => {
    const gas = type({ gasTestRequired: true, gasReadings: [{ name: 'LEL', nameAr: null, unit: '%LEL', min: null, max: 10 }, { name: 'O₂', nameAr: null, unit: '%vol', min: 19.5, max: 23.5 }] });
    expect(issueMissing(form({ readings: { LEL: '4' } }), gas, tEn).filter((m) => m.includes('O₂'))).toHaveLength(1);
    expect(issueMissing(form({ readings: { LEL: '4', 'O₂': '20.9' } }), gas, tEn)).toEqual([]);
    expect(issueMissing(form({ recentTest: true }), gas, tEn)).toEqual([]);
  });
  it('wants the rest of the readings once a new test is started, even with one on file', () => {
    const gas = type({ gasTestRequired: true, gasReadings: [{ name: 'LEL', nameAr: null, unit: '%LEL', min: null, max: 10 }, { name: 'CO', nameAr: null, unit: 'ppm', min: null, max: 25 }] });
    expect(issueMissing(form({ recentTest: true, readings: { LEL: '3' } }), gas, tEn)).toHaveLength(1);
  });
  it('does not ask for a test the type does not need', () => {
    const gas = type({ gasTestRequired: false, gasReadings: [{ name: 'LEL', nameAr: null, unit: '%LEL', min: null, max: 10 }] });
    expect(issueMissing(form(), gas, tEn)).toEqual([]);
  });
  it('blocks an answer set that holds a No', () => {
    expect(answerBlocked(['Yes', 'No'])).toBe(true);
    expect(answerBlocked(['Yes', 'NotApplicable', null])).toBe(false);
    expect(answerBlocked([])).toBe(false);
  });
  it('needs both signatures to close, with the hand-back name', () => {
    expect(closeMissing({ handBackSigned: true, issuerSigned: true, handBackName: 'Ali' }, tEn)).toEqual([]);
    expect(closeMissing({ handBackSigned: false, issuerSigned: true, handBackName: 'Ali' }, tEn)).toHaveLength(1);
    expect(closeMissing({ handBackSigned: true, issuerSigned: false, handBackName: ' ' }, tEn)).toHaveLength(2);
  });
});

describe('a gas test as it is sent', () => {
  const readings = [{ name: 'O₂', nameAr: null, unit: '%vol', min: 19.5, max: 23.5 }, { name: 'LEL', nameAr: null, unit: '%LEL', min: null, max: 10 }];
  it('carries the time the readings were taken, read on the organization\'s clock', () => {
    expect(gasTestBody(readings, { 'O₂': '20.9', LEL: '3' }, ' Altair ', '2026-12-05 11:40:00', 'Africa/Cairo')).toEqual({
      instrument: 'Altair', readings: [{ name: 'O₂', value: 20.9 }, { name: 'LEL', value: 3 }], takenAt: '2026-12-05T09:40:00.000Z',
    });
  });
  it('sends no time when none is chosen (the server takes now), and only the readings typed', () => {
    expect(gasTestBody(readings, { LEL: '3' }, '', null, 'Africa/Cairo')).toEqual({ instrument: null, readings: [{ name: 'LEL', value: 3 }], takenAt: null });
  });
});

describe('the cancel dialog', () => {
  it('names its dismiss button "Keep permit", so it is never read as a second cancel', () => {
    const permit = { id: 'p1', number: 'PTW-00012', rowVersion: 'AA' } as unknown as PermitDetail;
    const html = renderHtml(createElement(ReasonDialogBody, { permit, move: 'cancel', onClose: () => {}, onDone: async () => {} }));
    expect(html).toContain('Keep permit');
    const suspend = renderHtml(createElement(ReasonDialogBody, { permit, move: 'suspend', onClose: () => {}, onDone: async () => {} }));
    expect(suspend).not.toContain('Keep permit');
  });
});

describe('Issue dialog body', () => {
  const permit = { id: 'p1', holder: { name: 'Ali' }, gasTests: [], history: { firstIssuedAt: null } } as unknown as PermitDetail;
  it('keeps Issue off and lists what is missing', () => {
    const html = renderHtml(createElement(IssueBody, { permit, type: type(), onClose: () => {}, onDone: async () => {} }));
    expect(html).toContain('Fire extinguisher at the work?');
    expect(html).toMatch(/<button[^>]*disabled[^>]*>[\s\S]*?Issue/);
    expect(html).toContain('Receiver');
  });
  it('asks when the gas readings were taken', () => {
    const gas = type({ gasReadings: [{ name: 'LEL', nameAr: null, unit: '%LEL', min: null, max: 10 }] });
    const html = renderHtml(createElement(IssueBody, { permit, type: gas, onClose: () => {}, onDone: async () => {} }));
    expect(html).toContain('Readings taken at');
  });
});

describe('the board', () => {
  const area = (over: Record<string, unknown> = {}): BoardArea => ({
    locationId: 'l1', name: 'Boiler house', permits: [{
      id: 'p1', number: 'PTW-00012', typeName: 'Hot work', status: 'Issued', expired: false, workOrderId: 'w1', workOrderNumber: 'WO-00042', assetName: 'P-1 · Pump', holderName: 'Ali',
      holderCompany: 'Nile Works', validTo: plus(80), endsInMinutes: 80, locksOn: 1, locksTotal: 2, conflicts: [{ permitId: 'p2', number: 'PTW-00015', pointCode: 'IP-001' }], ...over,
    }],
  });
  it('shows time left, locks on and the conflict naming the other permit and the point', () => {
    const html = renderHtml(createElement(AreaBlock, { area: area() }));
    expect(html).toContain('Boiler house');
    expect(html).toContain('ends in 1 h 20 min');
    expect(html).toContain('1 of 2 locks');
    expect(html).toContain('PTW-00015 also relies on IP-001');
    expect(html).toContain('PTW-00012');
  });
  it('never shows a negative time for an expired permit', () => {
    const html = renderHtml(createElement(AreaBlock, { area: area({ expired: true, endsInMinutes: -25, conflicts: [] }) }));
    expect(html).toContain('Expired');
    expect(html).not.toContain('ends in');
    expect(html).not.toContain('-25');
  });
  it('says so when a permit has no locks', () => {
    const html = renderHtml(createElement(AreaBlock, { area: area({ locksTotal: 0, locksOn: 0, conflicts: [] }) }));
    expect(html).not.toContain('of 0');
    expect(html).toContain('No locks');
  });
});

describe('the printed permit', () => {
  const permit = {
    id: 'p1', number: 'PTW-00012', status: 'Issued', description: 'Weld the bracket', round: 1, rowVersion: 'AAAA',
    type: type(), workOrder: { id: 'w1', number: 'WO-00042', title: 'Replace bracket', status: 'InProgress' }, site: { id: 's1', name: 'Cairo Plant' }, area: { id: 'l1', name: 'Boiler house' },
    asset: { id: 'a1', name: 'P-1 · Pump' }, holder: { employeeId: null, companyId: 'c1', companyName: 'Nile Works', name: 'Ali', phone: null },
    history: { requestedAt: '2026-12-05T06:00:00Z', requestedByName: 'Sara', approvedAt: null, approvedByName: null, issuedAt: '2026-12-05T07:00:00Z', issuedByName: 'Omar', firstIssuedAt: '2026-12-05T07:00:00Z',
      validTo: '2026-12-05T15:00:00Z', suspendedAt: null, suspendedByName: null, suspendReason: null, closedAt: null, closedByName: null, closeNote: null, cancelledAt: null, cancelledByName: null,
      cancelReason: null, timesSuspended: 0, timesExpired: 0 },
    gasTests: [{ id: 'g1', takenAt: '2026-12-05T06:50:00Z', takenByName: 'Omar', instrument: 'GX-6', passed: true, readings: [{ name: 'LEL', unit: '%LEL', min: null, max: 10, value: 3 }] }],
    signatures: [
      { id: 's1', round: 1, role: 'Issuer', roleName: 'Issuer', signedByName: 'Omar', signedAt: '2026-12-05T07:00:00Z', attachmentId: 'att1' },
      { id: 's2', round: 1, role: 'Receiver', roleName: 'Receiver', signedByName: 'Ali Hassan', signedAt: '2026-12-05T07:00:00Z', attachmentId: null },
    ],
    answers: [{ text: 'Fire extinguisher at the work?', textAr: null, answer: 'Yes' }],
  } as unknown as PermitDetail;
  const safety = {
    hazards: [{ stepId: 'h1', hazardId: 'hz1', sequence: 1, code: 'FIRE', name: 'Fire', description: 'Fire: Keep an extinguisher near; Clear combustibles', answered: true }],
    requirements: [], planHasMore: false, gate: { reasons: [], completeReasons: [] },
    isolations: [{ id: 'i1', isolationPointId: 'ip1', sequence: 1, source: 'Asset', code: 'IP-001', where: 'Motor breaker', energyType: 'Electrical', lockType: 'BreakerLock', verifyMethod: 'VoltageTest',
      lockNumber: 'L-14', appliedAt: '2026-12-05T06:30:00Z', appliedByName: 'Omar', verifiedAt: '2026-12-05T06:40:00Z', verifiedByName: 'Omar', removedAt: null, removedByName: null,
      signedOffAt: null, signedOffByName: null, sharedWith: [], rowVersion: 'AAAA' }],
  } as unknown as WorkOrderSafety;

  it('lists everything on paper in English, left to right', () => {
    const html = renderHtml(createElement(PermitPrintBody, { p: permit, safety, orgName: 'Cairo Hotel', language: 'en', now: NOW }));
    expect(html).toContain('dir="ltr"');
    for (const word of ['Cairo Hotel', 'PTW-00012', 'Hot work', 'WO-00042', 'Cairo Plant', 'Boiler house', 'P-1 · Pump', 'Nile Works', 'Weld the bracket', 'Fire: Keep an extinguisher near',
      'IP-001', 'L-14', 'Fire extinguisher at the work?', 'LEL', 'GX-6', 'Omar', 'Ali Hassan']) expect(html, word).toContain(word);
    expect(html).toContain('/api/attachments/att1/content');
  });
  it('shows "signed by" for a signature without a picture', () => {
    const html = renderHtml(createElement(PermitPrintBody, { p: permit, safety, orgName: 'Cairo Hotel', language: 'en', now: NOW }));
    expect(html).toMatch(/signed by Ali Hassan at /i);
    expect(html).not.toMatch(/signed by Omar/i);
  });
  it('shows every time on the organization clock, whatever the browser zone is', () => {
    const cairo = renderHtml(createElement(PermitPrintBody, { p: permit, safety, orgName: 'Cairo Hotel', language: 'en', timeZone: 'Africa/Cairo', now: NOW }));
    expect(cairo).toContain('09:00'); // issued 07:00 UTC
    expect(cairo).toContain('17:00'); // valid to 15:00 UTC
    expect(cairo).not.toContain('15:00');
    const utc = renderHtml(createElement(PermitPrintBody, { p: permit, safety, orgName: 'Cairo Hotel', language: 'en', timeZone: 'UTC', now: NOW }));
    expect(utc).toContain('07:00');
    expect(utc).toContain('15:00');
  });
  it('is right to left in Arabic, with the Arabic words', async () => {
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try {
      const html = renderHtml(createElement(PermitPrintBody, { p: permit, safety, orgName: 'فندق القاهرة', language: 'ar', now: NOW }));
      expect(html).toContain('dir="rtl"');
      expect(html).toContain('lang="ar"');
      expect(html).toContain('موقّع من Ali Hassan');
      expect(html).toContain(String(at(ar, 'permitStatus.Issued')));
    } finally { await i18n.changeLanguage(before); }
  });
});

describe('words', () => {
  it('has the menu entry, the bell line and the reports group in both languages', () => {
    for (const [name, tree] of [['en', en], ['ar', ar]] as const) {
      for (const path of ['nav.permits', 'rep.cat.Safety', 'alerts.permits_one', 'alerts.permits_other']) expect(at(tree, path), `${name} ${path}`).toBeTruthy();
    }
  });
  it('has the permits words under one object in both languages', () => {
    expect(at(en, 'permits.endsIn')).toBeTruthy();
    expect(at(ar, 'permits.endsIn')).toBeTruthy();
  });
});
