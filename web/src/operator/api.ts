/** Raised when the console's session is gone (a 401 from any console call). The client app's own `cmms:unauthorized` is never used here. */
export const OPERATOR_SIGNED_OUT = 'cmx:operator-signed-out';

/**
 * The server's own titles that the pages route on. Source: ConsoleOperatorEndpoints.cs, `SignInAgain` (the pending sign-in step expired or
 * was refused) and `BadLink` (the setup link is expired or used; also the failure title of /auth/setup/confirm). Keep them in step.
 */
export const SIGN_IN_TIMED_OUT = 'Your sign-in timed out. Enter your e-mail and password again.';
export const SETUP_LINK_DEAD = 'This link has expired or was already used.';

/** Shown when a request gets no answer. */
export const NO_CONNECTION = 'No connection. Check your signal and try again.';

/** A refused console call: the HTTP status (0 when nothing answered) and the server's problem title as the message. */
export class OperatorApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.name = 'OperatorApiError';
    this.status = status;
  }
}

/**
 * A call to the console's API (`/api/operator`, 0.29.4): JSON in and out, the console's cookies only (same origin). A 401 tells the
 * console it is signed out; errors carry the status and the server's problem title.
 */
export async function operatorApi<T = void>(path: string, init?: Omit<RequestInit, 'body'> & { json?: unknown; form?: FormData }): Promise<T> {
  const { json, form, ...rest } = init ?? {};
  const headers = new Headers(rest.headers);
  headers.set('Accept', 'application/json');
  let body: string | FormData | undefined = form; // a form sets its own Content-Type (with the boundary)
  if (json !== undefined) { headers.set('Content-Type', 'application/json'); body = JSON.stringify(json); }
  let res: Response;
  try { res = await fetch(`/api/operator${path}`, { ...rest, headers, body, credentials: 'same-origin' }); }
  catch { throw new OperatorApiError(0, NO_CONNECTION); }
  if (!res.ok) {
    let title: string | undefined;
    try { title = ((await res.json()) as { title?: string }).title; } catch { /* not JSON */ }
    if (res.status === 401) window.dispatchEvent(new Event(OPERATOR_SIGNED_OUT));
    throw new OperatorApiError(res.status, title ?? `Request failed (${res.status})`);
  }
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const errorText = (e: unknown): string => (e instanceof Error ? e.message : String(e));

export type OperatorRole = 'Owner' | 'Support';
export type OperatorMe = { id: string; fullName: string; email: string; role: OperatorRole; recoveryCodesOutdated: boolean };
