import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { canSignOff, decisionBody, decisionOf, personPath, isDeactivated, progress, printFooter, reviewTimes, sitesText, twoStepText, type ReviewFile, type ReviewRow } from './accessReview';

const lookup = (tree: unknown, key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
const t = (key: string, v?: Record<string, unknown>) => `${key}|${JSON.stringify(v ?? {})}`;

const row = (over: Partial<ReviewRow> = {}): ReviewRow => ({
  personId: 'p1', kind: 'person', name: 'Sam', email: 'sam@example.test', type: 'office', roles: ['Viewer'], sites: ['Cairo'], branches: [], allSites: false,
  twoStep: [], lastSignInAt: null, createdAt: '2026-01-01T00:00:00Z', keys: [], decision: null, note: null, ...over,
});

describe('review progress', () => {
  it('counts the rows that have a decision', () => {
    expect(progress([row(), row({ personId: 'p2', decision: 'keep' }), row({ personId: 'p3', decision: 'changed' })])).toEqual({ decided: 2, total: 3 });
    expect(progress([])).toEqual({ decided: 0, total: 0 });
  });

  it('counts a deactivated row as decided, whichever word the server uses', () => {
    expect(progress([row({ decision: 'deactivated' }), row({ personId: 'p2', decision: 'deactivate' })])).toEqual({ decided: 2, total: 2 });
  });

  it('can be signed off only when every row is decided', () => {
    expect(canSignOff([row({ decision: 'keep' }), row({ personId: 'p2', decision: 'deactivated' })])).toBe(true);
    expect(canSignOff([row({ decision: 'keep' }), row({ personId: 'p2' })])).toBe(false);
  });

  it('cannot sign off a review with no rows', () => {
    expect(canSignOff([])).toBe(false);
  });
});

describe('decisions', () => {
  it('reads both words for deactivated, and nothing for no decision', () => {
    expect(isDeactivated('deactivate')).toBe(true);
    expect(isDeactivated('deactivated')).toBe(true);
    expect(isDeactivated('keep')).toBe(false);
    expect(isDeactivated(null)).toBe(false);
    expect(decisionOf(row({ decision: 'deactivate' }))).toBe('deactivated');
    expect(decisionOf(row({ decision: 'Keep' }))).toBe('keep');
    expect(decisionOf(row())).toBeNull();
    expect(decisionOf(row({ decision: 'something-else' }))).toBeNull();
  });
});

describe('what a row shows', () => {
  it('says All sites when the person has no site limit', () => {
    expect(sitesText(t, row({ allSites: true, sites: [] }))).toBe('accessReviews.allSites|{}');
    expect(sitesText(t, row({ sites: ['Cairo', 'Giza'], branches: ['Basement'] }))).toBe('Cairo, Giza · Basement');
    expect(sitesText(t, row({ sites: [] }))).toBe('—');
  });

  it('names the two-step methods, and says none when there are none', () => {
    expect(twoStepText(t, row({ twoStep: ['authenticator', 'passkey'] }))).toBe('accessReviews.method.authenticator|{}, accessReviews.method.passkey|{}');
    expect(twoStepText(t, row())).toBe('accessReviews.method.none|{}');
  });
});

describe('the print footer', () => {
  it('carries the verify link with the code and the fingerprint', () => {
    const f = printFooter('ABCD-1234', 'f'.repeat(64), 'https://cmx.example.test');
    expect(f).toContain('https://cmx.example.test/trust/verify?code=ABCD-1234');
    expect(f).toContain('f'.repeat(64));
  });

  it('does not double the slash at the end of the origin', () => {
    expect(printFooter('X1', 'ab', 'https://cmx.example.test/')).toContain('https://cmx.example.test/trust/verify?code=X1');
  });

  it('keeps the code safe inside the link', () => {
    expect(printFooter('A B&C', 'ab', 'https://cmx.example.test')).toContain('/trust/verify?code=A%20B%26C');
  });
});

describe('words in both languages', () => {
  const keys = [
    'title', 'intro', 'limited', 'start', 'continue', 'open', 'none', 'colStarted', 'colBy', 'colStatus', 'colProgress', 'statusOpen', 'statusSigned',
    'allSites', 'method.authenticator', 'method.passkey', 'method.recovery-codes', 'method.none',
    'keep', 'changed', 'deactivate', 'deactivated', 'note', 'openPerson', 'progress', 'signOff', 'signOffQuestion', 'signedOff', 'downloadJson', 'print',
    'fingerprint', 'verificationCode', 'verifyLink', 'rewritten', 'backToList', 'serviceAccount', 'keysTitle', 'notFound',
    'printTitle', 'printOrganization', 'printReviewer', 'printStarted', 'printSignedOff', 'printPeople', 'printVersion', 'printVerifyAt', 'printDecision', 'printType', 'printRoles', 'printSites', 'printTwoStep', 'printLastSignIn', 'printKeys',
  ];
  it('has every word in English and Arabic', () => {
    for (const k of keys) for (const tree of [en, ar]) expect(typeof lookup(tree, `accessReviews.${k}`), `accessReviews.${k}`).toBe('string');
  });
  it('shows the tab name', () => {
    for (const tree of [en, ar]) expect(typeof lookup(tree, 'securityOverview.tabReviews')).toBe('string');
    expect(lookup(en, 'securityOverview.tabReviews')).toBe('Access reviews');
  });
});

describe('opening the person and deciding', () => {
  it('opens a person on the Users tab and a service account on the API keys tab', () => {
    expect(personPath({ personId: 'abc', kind: 'person' })).toBe('/settings/users?edit=abc');
    expect(personPath({ personId: 'svc', kind: 'service-account' })).toBe('/settings/api-keys?account=svc');
  });

  it('sends "deactivate" for a deactivation, trims the note and sends none when it is empty', () => {
    expect(decisionBody('deactivated', ' left the company ')).toEqual({ decision: 'deactivate', note: 'left the company' });
    expect(decisionBody('keep', '  ')).toEqual({ decision: 'keep', note: null });
    expect(decisionBody('changed', 'role moved')).toEqual({ decision: 'changed', note: 'role moved' });
  });
});

describe('the printed review shows the organization\'s days (R70)', () => {
  // A winter date: Cairo is UTC+2 then, with no summer-time rule for this ICU's time-zone data to differ on (C3).
  const file = (timeZone?: string): Pick<ReviewFile, 'snapshot' | 'timeZone'> => ({
    snapshot: { organization: 'Acme', reviewer: 'Sam', startedAt: '2041-01-10T20:00:00Z', signedOffAt: '2041-01-10T22:30:00Z', cmxVersion: '0.30.0', rows: [] }, timeZone,
  });

  it('a time shortly after midnight in Cairo prints the Cairo day, not the UTC day', () => {
    const times = reviewTimes(file('Africa/Cairo'));
    expect(times.signedOffDay).toContain('11 Jan 2041'); // 22:30 UTC on 10 January is 00:30 on 11 January in Cairo (UTC+2 in winter)
    expect(times.signedOff).toContain('11 Jan 2041');
    expect(times.signedOff).toContain('00:30');
    expect(times.started).toContain('10 Jan 2041'); // 22:00 in Cairo, still the 10th
    expect(times.day('2041-01-10T22:30:00Z')).toContain('11 Jan 2041');
    expect(times.day(null)).toBe('—');
  });

  it('an organization in UTC prints the UTC day', () => {
    expect(reviewTimes(file('UTC')).signedOffDay).toContain('10 Jan 2041');
  });

  it('an Arabic reader gets the dates in Arabic, still the organization\'s day (E8)', async () => {
    try {
      await i18n.changeLanguage('ar');
      const arabic = new Intl.DateTimeFormat('ar-EG-u-nu-latn', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Africa/Cairo' }).format(new Date('2041-01-10T22:30:00Z'));
      expect(reviewTimes(file('Africa/Cairo')).signedOffDay).toBe(arabic);
      expect(arabic).not.toBe('11 Jan 2041');
    } finally { await i18n.changeLanguage('en'); }
  });
});
