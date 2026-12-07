import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { ARABIC_MIN_SHARE, arabicShare, KEPT_LATIN } from './arabic';

/** D7: the 70 % Arabic rule for Arabic help text, and its kept-Latin words. */
describe('arabicShare', () => {
  it('counts Arabic letters among all letters', () => {
    expect(arabicShare('افتح أمر العمل')).toBe(1);
    expect(arabicShare('Open the work order')).toBe(0);
    expect(arabicShare('افتح Asset')).toBeCloseTo(4 / 9);
  });

  it('leaves out labels, values, bold marks and the kept-Latin words', () => {
    expect(arabicShare('اضغط [[tech.startWork]] للبدء')).toBe(1);
    expect(arabicShare('قُرئ {{read}} من {{total}}')).toBe(1);
    expect(arabicShare('مثل «أمر عمل» أو «WO».')).toBe(1);
    expect(arabicShare('قراءة 20 kWh من عداد PM')).toBe(1);
    expect(arabicShare('**WO** 12')).toBeNull(); // no letter left: passes
  });

  it('keeps a kept word only as a whole word', () => {
    expect(arabicShare('WOrk')).toBe(0);
    expect(arabicShare('مثل PMs')).toBeLessThan(ARABIC_MIN_SHARE);
  });
});

describe('KEPT_LATIN', () => {
  it('holds every kept-Latin word of the server\'s Arabic coverage test, the help abbreviations and the units', () => {
    const cs = readFileSync(fileURLToPath(new URL('../../../server/FourC.Cmms.Tests/ArabicCoverageTests.cs', import.meta.url)), 'utf8');
    const array = /KeptLatin\s*=\s*\[([^\]]*)\]/.exec(cs)?.[1] ?? '';
    const server = [...array.matchAll(/"([^"]+)"/g)].map((m) => m[1]);
    expect(server.length).toBeGreaterThan(10);
    expect(server.filter((w) => !KEPT_LATIN.includes(w))).toEqual([]);
    for (const w of ['QR', 'PM', 'KPI', 'AI', 'GPS', 'API', 'WO', 'PO', 'PR', 'LOTO', 'PTW', 'kW', 'kWh', 'Hz', 'bar', 'psi', 'rpm', 'kg', 'min'])
      expect(KEPT_LATIN).toContain(w);
  });
});
