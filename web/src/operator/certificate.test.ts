import { describe, expect, it } from 'vitest';
import { countLines, looksLikeAddress, statusLine } from './certificate';
import { verifyLink } from '@/pages/settings/accessReview';

describe('deletion certificate', () => {
  it('says plainly that a certificate is provisional until the Ireland purge is marked', () => {
    const line = statusLine({ final: false, irelandPurgedAt: null });
    expect(line).toMatch(/^Provisional/);
    expect(line).toContain('about five weeks');
    expect(line).toContain('35 days');
    expect(line).not.toContain('30 days');
  });

  it('says final, with the purge date', () => {
    const line = statusLine({ final: true, irelandPurgedAt: '2026-03-05T09:00:00Z' });
    expect(line).toMatch(/^Final/);
    expect(line).toContain('5 Mar 2026');
    expect(line).not.toContain('30 days');
  });

  it('lists what was removed, biggest first, leaving out empty kinds', () => {
    expect(countLines({ workOrders: 0, assets: 12, users: 40, parts: 12 })).toEqual([
      { kind: 'users', count: 40 }, { kind: 'assets', count: 12 }, { kind: 'parts', count: 12 }]);
  });

  it('links the verify page with the code, whatever the origin ends with', () => {
    expect(verifyLink('ABCD-EFGH-JKLM-NPQR', 'https://cmx.cworks.com.eg/')).toBe('https://cmx.cworks.com.eg/trust/verify?code=ABCD-EFGH-JKLM-NPQR');
  });

  it('checks an address roughly before sending', () => {
    expect(looksLikeAddress(' auditor@example.com ')).toBe(true);
    for (const bad of ['', 'nope', 'a@b', 'a b@c.com', 'a@x.com; b@y.com']) expect(looksLikeAddress(bad)).toBe(false);
  });
});
