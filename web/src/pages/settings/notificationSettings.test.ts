import { describe, expect, it } from 'vitest';
import { canSendTestEmail } from './NotificationSettings';

describe('the test e-mail (0.30.2)', () => {
  it('is not offered in a CWorks support visit', () => {
    expect(canSendTestEmail({ support: { visitId: 'v' } })).toBe(false);
  });
  it('is offered to everyone else', () => {
    expect(canSendTestEmail({ support: null })).toBe(true);
    expect(canSendTestEmail({})).toBe(true);
    expect(canSendTestEmail(null)).toBe(true);
    expect(canSendTestEmail(undefined)).toBe(true);
  });
});
