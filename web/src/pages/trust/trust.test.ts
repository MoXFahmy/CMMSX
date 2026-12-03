import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { ApiError } from '@/api/client';
import { LAST_UPDATED, contactHref, deletionFacts, reviewFacts, sections, showTrustLink, trustView, verifyFailure, type TrustInfo, type VerifyDeletion, type VerifyReview } from './trust';

const lookup = (tree: unknown, key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);
const t = (key: string, v?: Record<string, unknown>) => `${key}|${JSON.stringify(v ?? {})}`;
const info = (over: Partial<TrustInfo> = {}): TrustInfo => ({ published: false, securityContact: null, ...over });

describe('the trust page and its links (D9)', () => {
  it('shows "coming soon" while unpublished, and the page once published', () => {
    expect(trustView(info())).toBe('coming-soon');
    expect(trustView(info({ published: true }))).toBe('page');
  });

  it('shows "coming soon" when the answer is missing or failed', () => {
    expect(trustView(undefined)).toBe('coming-soon');
    expect(trustView(null)).toBe('coming-soon');
  });

  it('hides the sign-in footer and security page links until published', () => {
    expect(showTrustLink(info())).toBe(false);
    expect(showTrustLink(undefined)).toBe(false);
    expect(showTrustLink(info({ published: true }))).toBe(true);
  });
});

describe('the sections (§7.5)', () => {
  const list = sections();

  it('are the eight, in order', () => {
    expect(list.map((s) => s.id)).toEqual(['where', 'encryption', 'backups', 'access', 'rights', 'subprocessors', 'ai', 'report']);
  });

  it('have every text in both languages', () => {
    const keys = ['trust.title', 'trust.intro', 'trust.comingSoon', 'trust.lastUpdated', 'trust.verifyLink', 'trust.link', 'trust.report.noContact', 'trust.report.contact',
      ...list.flatMap((s) => [s.title, ...s.items.map((i) => i.key)])];
    for (const tree of [en, ar]) for (const k of keys) expect(typeof lookup(tree, k), k).toBe('string');
    // The Arabic is its own text, not the English left in place.
    for (const k of keys) expect(lookup(ar, k), k).not.toBe(lookup(en, k));
  });

  it('every text key is under trust.', () => {
    for (const s of list) { expect(s.title.startsWith('trust.')).toBe(true); for (const i of s.items) expect(i.key.startsWith('trust.')).toBe(true); }
  });

  it('never says 30 days for the copies in Ireland (R65), and says 35 days (about five weeks)', () => {
    const texts = (tree: unknown) => list.flatMap((s) => s.items.map((i) => String(lookup(tree, i.key))));
    expect(texts(en).join('\n')).toContain('35 days (about five weeks)');
    expect(texts(en).join('\n')).not.toMatch(/\b30 days\b/);
  });

  it('says in one paragraph that CWorks staff can open an organization and that the client sees every visit (0.30.1)', () => {
    const access = sections().find((s) => s.id === 'access')!;
    expect(access.items.filter((i) => i.key === 'trust.access.p4')).toHaveLength(1);
    const text = String(lookup(en, 'trust.access.p4'));
    expect(text).toContain('open a client');
    expect(text).toContain('Every visit and every change is shown to the client');
    expect(text).toContain('two-step');
    expect(String(lookup(ar, 'trust.access.p4'))).toContain('CWorks');
  });

  it('says only a saved reading keeps its nameplate photos (0.32.0)', () => {
    const text = String(lookup(en, 'trust.ai.i5'));
    expect(text).toContain('When the reading is saved, its photos stay on the asset');
    expect(text).toContain('discarded, or nobody saves it within a month, its photos are deleted');
    expect(text).not.toContain('The photos stay on the asset');
    expect(String(lookup(ar, 'trust.ai.i5'))).toContain('حُذفت صورها');
  });

  it('keeps product names in Latin script in Arabic', () => {
    const arabic = JSON.stringify((ar as { trust: unknown }).trust);
    for (const name of ['CMX', 'AWS', 'Anthropic', 'Firebase']) expect(arabic).toContain(name);
  });

  it('has a last-updated date', () => {
    expect(LAST_UPDATED).toMatch(/^\d{4}-\d{2}-\d{2}$/);
  });
});

describe('the verify page', () => {
  it('tells a missing record, a wait and anything else apart', () => {
    expect(verifyFailure(new ApiError(404, 'Not found.'))).toBe('not-found');
    expect(verifyFailure(new ApiError(429, 'Too many attempts'))).toBe('rate-limited');
    expect(verifyFailure(new ApiError(0, 'No connection.'))).toBe('error');
    expect(verifyFailure(new ApiError(500, 'Request failed'))).toBe('error');
    expect(verifyFailure(new Error('x'))).toBe('error');
  });

  it('lists a review\'s facts: organization, who, when, people, fingerprint', () => {
    const r: VerifyReview = { kind: 'access-review', organization: 'Acme', signedOffBy: 'Sam', signedOffAt: '2026-11-30T10:00:00Z', people: 4, fingerprint: 'abc123', timeZone: 'Africa/Cairo' };
    const rows = reviewFacts(t, r);
    expect(rows.map((x) => x.label)).toEqual(['trustVerify.review.organization|{}', 'trustVerify.review.signedOffBy|{}', 'trustVerify.review.signedOffAt|{}', 'trustVerify.review.people|{}', 'trustVerify.review.fingerprint|{}']);
    expect(rows[0].value).toBe('Acme');
    expect(rows[1].value).toBe('Sam');
    expect(rows[3].value).toBe('4');
    expect(rows[4].value).toBe('abc123');
  });

  it('dates follow the reader\'s language, in the organization\'s zone (E8)', async () => {
    const r: VerifyReview = { kind: 'access-review', organization: 'Acme', signedOffBy: 'Sam', signedOffAt: '2027-01-10T22:30:00Z', people: 4, fingerprint: 'abc123', timeZone: 'Africa/Cairo' };
    expect(reviewFacts(t, r)[2].value).toContain('11 Jan 2027');
    try {
      await i18n.changeLanguage('ar');
      const arabic = new Intl.DateTimeFormat('ar-EG-u-nu-latn', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', timeZone: 'Africa/Cairo' })
        .format(new Date('2027-01-10T22:30:00Z'));
      expect(reviewFacts(t, r)[2].value).toBe(arabic);
      expect(reviewFacts(t, r)[2].value).not.toContain('Jan');
    } finally { await i18n.changeLanguage('en'); }
  });

  it('lists a deletion\'s facts, with final or provisional and the Ireland purge', () => {
    const d: VerifyDeletion = { kind: 'deletion', clientName: 'Acme', deletedAt: '2027-01-10T10:00:00Z', final: false, irelandPurgedAt: null, databaseCopiesGoneBy: '2028-01-10', timeZone: 'Africa/Cairo' };
    const rows = deletionFacts(t, d);
    expect(rows.map((x) => x.label)).toEqual(['trustVerify.deletion.clientName|{}', 'trustVerify.deletion.deletedAt|{}', 'trustVerify.deletion.status|{}', 'trustVerify.deletion.irelandPurgedAt|{}', 'trustVerify.deletion.databaseCopiesGoneBy|{}']);
    expect(rows[2].value).toBe('trustVerify.deletion.provisional|{}');
    expect(rows[3].value).toBe('trustVerify.deletion.irelandPending|{}');
    const done = deletionFacts(t, { ...d, final: true, irelandPurgedAt: '2027-02-01T10:00:00Z' });
    expect(done[2].value).toBe('trustVerify.deletion.final|{}');
    expect(done[3].value).toContain('2027');
  });

  it('has its texts in both languages', () => {
    const keys = ['title', 'intro', 'codeLabel', 'codePlaceholder', 'check', 'notFound', 'rateLimited', 'error', 'review.title', 'review.organization', 'review.signedOffBy', 'review.signedOffAt',
      'review.people', 'review.fingerprint', 'review.note', 'deletion.title', 'deletion.clientName', 'deletion.deletedAt', 'deletion.status', 'deletion.final', 'deletion.provisional',
      'deletion.irelandPurgedAt', 'deletion.irelandPending', 'deletion.databaseCopiesGoneBy', 'deletion.note', 'deletion.noteProvisional', 'back'].map((k) => `trustVerify.${k}`);
    for (const tree of [en, ar]) for (const k of keys) expect(typeof lookup(tree, k), k).toBe('string');
  });
});

describe('claims that must stay accurate (fix round 1)', () => {
  const all = (tree: unknown) => sections().flatMap((s) => s.items.map((i) => String(lookup(tree, i.key)))).join('\n');

  it('does not say a quarterly recovery rehearsal has happened, and does not call the continuous copy locked', () => {
    expect(all(en)).not.toContain('is rehearsed every quarter');
    expect(all(en)).toContain('plans to rehearse');
    expect(all(en)).toContain('The backup vault and the buckets in Ireland are locked');
  });

  it('says the Ireland purge covers file copies, and database copies expire in London and in Ireland', () => {
    const text = all(en);
    // Every file folder dr-purge-org.sh empties: attachments, the logo and exports (the id without dashes), import uploads (with dashes).
    expect(text).toContain('The file copies kept in Ireland (attachments, logos, import uploads and export copies) are purged by CWorks within 35 days (about five weeks) of the deletion');
    expect(text).toContain('database copies, in London and in Ireland, within about 12 months');
  });

  it('says where the web connection stops being HTTPS, and that session limits are for the web', () => {
    expect(all(en)).toContain('it is not encrypted again on that last step');
    // TLS 1.2 is the minimum on the site's own address only; the old CloudFront address still accepts older versions.
    expect(all(en)).toContain('TLS 1.2 or newer on cmx.cworks.com.eg');
    expect(all(ar)).toContain('cmx.cworks.com.eg');
    expect(all(en)).toContain('The Android app keeps its own 30-day sign-in');
  });

  it('lists loading data into a client among the console abilities', () => {
    expect(sections().find((s) => s.id === 'access')!.items.filter((i) => i.key.startsWith('trust.access2.'))).toHaveLength(7);
    expect(all(en)).toContain('4CSQL backup');
    expect(all(en)).toContain('import Excel workbooks');
  });
});

describe('the contact link', () => {
  it('links an e-mail address, mailto, https and tel contacts', () => {
    expect(contactHref('team@trust-test.example')).toBe('mailto:team@trust-test.example');
    expect(contactHref('mailto:team@trust-test.example')).toBe('mailto:team@trust-test.example');
    expect(contactHref('https://security.trust-test.example/report')).toBe('https://security.trust-test.example/report');
    expect(contactHref('tel:+20100000000')).toBe('tel:+20100000000');
  });

  it('refuses everything else', () => {
    for (const c of [null, undefined, '', '  ', 'javascript:alert(1)', 'http://x.example', 'data:text/html,x', 'two words@x.example', 'a@b.example\nx', 'not a contact']) expect(contactHref(c), String(c)).toBeNull();
  });
});
