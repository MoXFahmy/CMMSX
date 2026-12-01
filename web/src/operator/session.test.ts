import { QueryClient } from '@tanstack/react-query';
import { describe, expect, it } from 'vitest';
import { OperatorApiError, SIGN_IN_TIMED_OUT } from './api';
import { ME_KEY, codeFailure, codeRequest, markSignedIn, meStaleTime, needsNewCodes, signOutEnded } from './session';
import { railItems } from './Shell';

describe('console session decisions (0.29.4)', () => {
  it('after sign-in, an earlier cached "nobody" is stale so the shell asks again', async () => {
    const qc = new QueryClient();
    qc.setQueryData(ME_KEY, null);
    await markSignedIn(qc);
    expect(qc.getQueryState(ME_KEY)!.isInvalidated).toBe(true);
  });

  it('only a real operator is cached for a minute; "nobody" is never fresh', () => {
    expect(meStaleTime(null)).toBe(0);
    expect(meStaleTime(undefined)).toBe(0);
    expect(meStaleTime({ id: '1', fullName: 'A', email: 'a@b.c', role: 'Owner', recoveryCodesOutdated: false })).toBe(60_000);
  });

  it('a timed-out step goes back to the password; a wrong code stays on the code step', () => {
    expect(codeFailure(SIGN_IN_TIMED_OUT)).toBe('password');
    expect(codeFailure("That code isn't right. Check your authenticator app and try again.")).toBe('code');
  });

  it('recovery mode sends recoveryCode, otherwise code', () => {
    expect(codeRequest(true, ' ABCD-1234 ')).toEqual({ recoveryCode: 'ABCD-1234' });
    expect(codeRequest(false, '123456')).toEqual({ code: '123456' });
  });

  it('a failed sign-out keeps the session, except when it was already gone', () => {
    expect(signOutEnded(undefined)).toBe(true);
    expect(signOutEnded(new OperatorApiError(401, 'x'))).toBe(true);
    expect(signOutEnded(new OperatorApiError(500, 'x'))).toBe(false);
    expect(signOutEnded(new OperatorApiError(0, 'No connection.'))).toBe(false);
  });

  it('Support does not see Operators in the rail; Owners do', () => {
    expect(railItems('Support').map((i) => i.label)).toEqual(['Clients', 'Deletions', 'Log']);
    expect(railItems('Owner').map((i) => i.label)).toContain('Operators');
  });
});

describe('old recovery codes (0.30.0)', () => {
  it('asks for new codes only when the server says the old format is still held', () => {
    const me = { id: '1', fullName: 'A', email: 'a@b.c', role: 'Owner' as const };
    expect(needsNewCodes({ ...me, recoveryCodesOutdated: true })).toBe(true);
    expect(needsNewCodes({ ...me, recoveryCodesOutdated: false })).toBe(false);
    expect(needsNewCodes(null)).toBe(false);
    expect(needsNewCodes(undefined)).toBe(false);
  });
});
