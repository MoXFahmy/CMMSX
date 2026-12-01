/** Helpers for two-step sign-in (0.30.0): codes, the methods a sign-in offers, passkeys on the web only, the recovery-codes file. */

import i18n from '@/i18n';
import { ApiError } from '@/api/client';

export type TwoStepMethod = 'authenticator' | 'recovery' | 'passkey';
const METHODS: readonly TwoStepMethod[] = ['authenticator', 'recovery', 'passkey'];

/** The second steps a `403 two-step` answer offers on this device, in the server's order; anything unknown drops out. */
export function methodsOf(body: unknown): TwoStepMethod[] {
  const list = body && typeof body === 'object' ? (body as { methods?: unknown }).methods : undefined;
  if (!Array.isArray(list)) return [];
  const out: TwoStepMethod[] = [];
  for (const m of list) if (METHODS.includes(m as TwoStepMethod) && !out.includes(m as TwoStepMethod)) out.push(m as TwoStepMethod);
  return out;
}

/** What is typed in the code box, as an authenticator code: ASCII digits only, at most six. */
export function normaliseCode(input: string): string {
  return input.replace(/[^0-9]/g, '').slice(0, 6);
}

/** Whether what is typed is a recovery code (`XXXX-XXXX`, with or without its dash or spaces) rather than a six-digit authenticator code. */
export function looksLikeRecoveryCode(input: string): boolean {
  const plain = input.replace(/[-\s]/g, '');
  return /^[A-Za-z0-9]{8}$/.test(plain);
}

/**
 * The proof to send with a sensitive change (a current code or an unused recovery code), or nothing: a blank proof is sent as nothing, and the
 * server then accepts a sign-in that passed a second step in the last 15 minutes. `/recovery-codes` and `/off` read only `code`, which takes
 * either kind (`codeOnly`); the others have a field for each.
 */
export function proofOf(input: string, fields: 'both' | 'codeOnly' = 'both'): { code?: string; recoveryCode?: string } {
  const text = input.trim();
  if (!text) return {};
  if (looksLikeRecoveryCode(text)) return fields === 'codeOnly' ? { code: text } : { recoveryCode: text };
  return { code: normaliseCode(text) };
}

/** An authenticator-app address for the "Open in authenticator app" link: only `otpauth://`, never anything else a response could carry. */
export function otpauthHref(uri: string | null | undefined): string | null {
  return typeof uri === 'string' && /^otpauth:\/\//i.test(uri) ? uri : null;
}

/** A phone or tablet browser, or the Android app: it can't scan its own screen, so setup offers the link instead. */
export function isPhone(userAgent: string): boolean {
  return /Android|iPhone|iPad|iPod|Mobile|4CCMMS-Android\//i.test(userAgent);
}

/**
 * Whether to offer passkeys here: only on the web (never in the Android app, which can't use them), in a browser that has WebAuthn, and on the
 * public host (a passkey is tied to its domain; the old CloudFront address still answers but can't use one). `publicHost` is the site's own
 * host when the server says it; null means unknown, in which case the CloudFront address is still left out.
 */
export function passkeysOffered(userAgent: string, host: string, publicHost: string | null, hasWebAuthn: boolean): boolean {
  if (!hasWebAuthn) return false;
  if (/4CCMMS-Android\//.test(userAgent)) return false;
  const here = host.toLowerCase().replace(/:\d+$/, '');
  if (here.endsWith('.cloudfront.net')) return false;
  if (publicHost && here !== publicHost.toLowerCase().replace(/:\d+$/, '')) return false;
  return true;
}

const pad = (n: number) => String(n).padStart(2, '0');
const dateOf = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;

/** The name of the downloaded file. */
export const codesFileName = (now: Date = new Date()) => `cmx-recovery-codes-${dateOf(now)}.txt`;

/** The recovery codes as a text file to keep: a heading, the organization, the date, then one code per line. */
export function codesFile(codes: string[], orgName: string, extra: { now?: Date; title?: string; note?: string } = {}): string {
  const { now = new Date(), title = 'CMX recovery codes', note = 'Each code works once. Keep them somewhere safe.' } = extra;
  return [title, ...(orgName ? [orgName] : []), dateOf(now), '', note, '', ...codes, ''].join('\n');
}

/**
 * The server's own words for a refusal (already in the reader's language): its `title`, not the fixed message the client keeps for a 403. Else
 * the message of an error made here with translated text (a plain `Error`). Never English the reader didn't choose: a browser's own text (a
 * passkey prompt's DOMException, a TypeError) or the client's fixed messages become "no connection" or "something went wrong", translated.
 */
export function titleOf(e: unknown): string {
  if (e && typeof e === 'object') {
    const title = (e as { body?: { title?: unknown } }).body?.title;
    if (typeof title === 'string' && title) return title;
  }
  if (e instanceof ApiError) return i18n.t(e.status === 0 ? 'auth.noConnection' : 'auth.somethingWrong');
  if (e instanceof Error && Object.getPrototypeOf(e) === Error.prototype && e.message) return e.message;
  return i18n.t('auth.somethingWrong');
}

/** The extra line a refusal carries (the clock hint after a code from a few steps away), when it asks for one. */
export function hintOf(e: unknown): string | null {
  const body = e && typeof e === 'object' ? (e as { body?: { hint?: unknown; detail?: unknown } }).body : undefined;
  return body?.hint === 'check-time' && typeof body.detail === 'string' && body.detail ? body.detail : null;
}

/** The offered methods that can be used here: a passkey only where passkeys are offered (not the CloudFront address, not a browser without them). */
export function usableMethods(methods: TwoStepMethod[], passkeysHere: boolean): TwoStepMethod[] {
  return methods.filter((m) => m !== 'passkey' || passkeysHere);
}
