import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { seatsLine } from './seats';

const t = i18n.t.bind(i18n) as never;

describe('seatsLine (0.29.4)', () => {
  it('says how much of each limit is used', () => {
    expect(seatsLine({ office: 4, officeLimit: 5, technicians: 12, technicianLimit: 15, requesters: 31 }, t))
      .toBe('4 of 5 office users · 12 of 15 technicians · 31 requesters');
  });

  it('a type with no limit shows only its count', () => {
    expect(seatsLine({ office: 4, officeLimit: null, technicians: 12, technicianLimit: null, requesters: 31 }, t))
      .toBe('4 office users · 12 technicians · 31 requesters');
    expect(seatsLine({ office: 4, officeLimit: 5, technicians: 12, technicianLimit: null, requesters: 31 }, t))
      .toBe('4 of 5 office users · 12 technicians · 31 requesters');
  });

  it('keeps singular and plural apart', () => {
    expect(seatsLine({ office: 1, officeLimit: 1, technicians: 1, technicianLimit: null, requesters: 1 }, t))
      .toBe('1 of 1 office user · 1 technician · 1 requester');
  });

  it('reads in Arabic with the plural forms', async () => {
    await i18n.changeLanguage('ar');
    try {
      const line = seatsLine({ office: 4, officeLimit: 5, technicians: 2, technicianLimit: null, requesters: 31 }, i18n.t.bind(i18n) as never);
      expect(line).toContain('4');
      expect(line).toContain('5');
      expect(line).not.toContain('seats.');
      expect(line).not.toMatch(/office|technician|requester/);
    } finally { await i18n.changeLanguage('en'); }
  });
});
