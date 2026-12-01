import type { QueryClient } from '@tanstack/react-query';
import { OperatorApiError, SIGN_IN_TIMED_OUT, operatorApi, type OperatorMe } from './api';

export const ME_KEY = ['operator', 'me'];

/** Who is signed in; null when nobody is (a 401). */
export const fetchMe = () => operatorApi<OperatorMe>('/auth/me').catch((e) => { if (e instanceof OperatorApiError && e.status === 401) return null; throw e; });

/** "Not signed in" is never trusted for long: only a real operator is cached for a minute. */
export const meStaleTime = (data: OperatorMe | null | undefined) => (data ? 60_000 : 0);

/** After a sign-in: whatever was cached about "nobody" is stale, so the shell asks again before deciding. */
export const markSignedIn = (qc: QueryClient) => qc.invalidateQueries({ queryKey: ME_KEY });

/** The body of the code step: the authenticator's code, or a recovery code. */
export const codeRequest = (useRecovery: boolean, value: string) => (useRecovery ? { recoveryCode: value.trim() } : { code: value.trim() });

/** What a refused code step means: a timed-out step goes back to the password, anything else stays on the code (cleared). */
export const codeFailure = (message: string): 'password' | 'code' => (message === SIGN_IN_TIMED_OUT ? 'password' : 'code');

/** Whether a failed sign-out still ends the session: only when it worked or the session was already gone (401). */
export const signOutEnded = (error: unknown): boolean => error == null || (error instanceof OperatorApiError && error.status === 401);

/** Whether the signed-in operator still holds recovery codes in the pre-0.30.0 format and should make new ones (the server says so). */
export const needsNewCodes = (me: { recoveryCodesOutdated?: boolean } | null | undefined): boolean => me?.recoveryCodesOutdated === true;
