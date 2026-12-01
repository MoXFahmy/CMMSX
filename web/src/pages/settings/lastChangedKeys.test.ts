import { describe, expect, it } from 'vitest';
import { CONTRACT_KEYS, LISTS_KEYS, NOTIFICATION_KEYS, ORGANIZATION_KEYS, PURCHASING_KEYS } from './lastChangedKeys';

describe('each settings page asks "Last changed by" for its own keys only', () => {
  const pages = { organization: ORGANIZATION_KEYS, notifications: NOTIFICATION_KEYS, purchasing: PURCHASING_KEYS, contracts: CONTRACT_KEYS, lists: LISTS_KEYS };

  it('shares no key between pages, and none twice', () => {
    const all = Object.values(pages).flat();
    expect(new Set(all).size).toBe(all.length);
  });

  it('keeps the other pages\' settings off the organization page, and includes the name', () => {
    expect(ORGANIZATION_KEYS).toContain('name');
    expect(ORGANIZATION_KEYS).toContain('settings.timeZone');
    // What a failed checklist step raises, saved by the Organization card too (B2).
    expect(ORGANIZATION_KEYS).toContain('settings.followUpDefault');
    expect(ORGANIZATION_KEYS).toContain('settings.followUpTemplateId');
    for (const k of [...NOTIFICATION_KEYS, ...PURCHASING_KEYS, ...CONTRACT_KEYS, ...LISTS_KEYS]) expect(ORGANIZATION_KEYS).not.toContain(k);
    expect(ORGANIZATION_KEYS.filter((k) => k !== 'name').every((k) => /^settings\.[a-z][A-Za-z]+$/.test(k))).toBe(true);
    expect(ORGANIZATION_KEYS.some((k) => k.endsWith('*'))).toBe(false); // never "any setting"
  });

  it('names the keys the other pages save', () => {
    expect(NOTIFICATION_KEYS).toEqual(['settings.emailEnabled', 'settings.disabledEmails', 'settings.emailRecipients']);
    expect(PURCHASING_KEYS).toEqual(['settings.purchaseRequestRecipientIds']);
    expect(CONTRACT_KEYS).toEqual(['settings.contractAlertRecipientIds']);
  });
});
