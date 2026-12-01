import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import type { User } from '@/api/types';
import { deactivateBody, dueColor, dueText, inactiveText, isYou, othersSignedIn } from './securityOverview';

const lookup = (tree: unknown, key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
const t = (key: string, v?: Record<string, unknown>) => `${key}|${JSON.stringify(v ?? {})}`;

describe('access review text (0.30.0)', () => {
  it('says overdue with the date it was due', () => {
    const r = { lastSignedOffAt: '2026-06-01T08:00:00Z', dueOn: '2026-09-01', overdue: true };
    expect(dueText(t, r)).toBe('securityOverview.review.overdue|{"date":"01 Sep 2026"}');
    expect(dueColor(r)).toBe('red');
  });

  it('says due on a date', () => {
    const r = { lastSignedOffAt: '2026-11-01T08:00:00Z', dueOn: '2027-02-01', overdue: false };
    expect(dueText(t, r)).toBe('securityOverview.review.due|{"date":"01 Feb 2027"}');
    expect(dueColor(r)).toBe('teal');
  });

  it('says there is no review yet, and is never overdue', () => {
    const r = { lastSignedOffAt: null, dueOn: null, overdue: false };
    expect(dueText(t, r)).toBe('securityOverview.review.never|{}');
    expect(dueColor(r)).toBe('gray');
  });

  it('has its words in both languages', () => {
    const keys = ['review.overdue', 'review.due', 'review.never', 'inactive.invitation', 'inactive.noSignIn', 'inactive.neverSignedIn'];
    for (const k of keys) for (const tree of [en, ar]) expect(typeof lookup(tree, `securityOverview.${k}`)).toBe('string');
    expect(lookup(en, 'securityOverview.review.never')).toBe('No access review yet');
    expect(lookup(en, 'securityOverview.review.overdue') as string).toContain('{{date}}');
  });
});

describe('quiet people', () => {
  it('says why each is listed', () => {
    expect(inactiveText(t, { id: '1', name: 'A', lastSignInAt: '2026-01-05T00:00:00Z', invitedAt: null, kind: 'no-sign-in' })).toBe('securityOverview.inactive.noSignIn|{"date":"05 Jan 2026"}');
    expect(inactiveText(t, { id: '2', name: 'B', lastSignInAt: null, invitedAt: '2026-02-01T00:00:00Z', kind: 'invitation' })).toBe('securityOverview.inactive.invitation|{"date":"01 Feb 2026"}');
    expect(inactiveText(t, { id: '3', name: 'C', lastSignInAt: null, invitedAt: null, kind: 'no-sign-in' })).toBe('securityOverview.inactive.neverSignedIn|{}');
  });

  it('deactivates through the user update with everything else as it was', () => {
    const u = { id: 'u', fullName: 'Sam', email: 's@x.test', isActive: true, createdAt: '', roles: [{ roleId: 'r1', name: 'Viewer' }], siteIds: ['s1'], purchaseApprovalLimit: 500 } as User;
    expect(deactivateBody(u)).toEqual({ fullName: 'Sam', email: 's@x.test', jobTitle: '', phone: '', isActive: false, roleIds: ['r1'], purchaseApprovalLimit: 500, siteIds: ['s1'], locationIds: [], password: null, invite: false });
  });
});

describe('signing out the others (R56)', () => {
  const list = [{ id: 'me', name: 'Admin' }, { id: 'b', name: 'Bo' }];
  it('marks you and leaves the button for the others only', () => {
    expect(isYou(list[0], 'me')).toBe(true);
    expect(isYou(list[1], 'me')).toBe(false);
    expect(othersSignedIn(list, 'me')).toEqual([list[1]]);
    expect(othersSignedIn([list[0]], 'me')).toEqual([]);
  });
  it('has the new words in both languages', () => {
    for (const k of ['you', 'setUpYours', 'setUpLink']) for (const tree of [en, ar]) expect(typeof lookup(tree, `securityOverview.signedIn.${k}`)).toBe('string');
    for (const k of ['limited', 'inactive.notFound']) for (const tree of [en, ar]) expect(typeof lookup(tree, `securityOverview.${k}`)).toBe('string');
    expect(lookup(en, 'securityOverview.limited')).toBe('Only administrators who see every site can open this page.');
  });
});
