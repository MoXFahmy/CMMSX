/** Passkeys in the browser (0.30.0): the server's options (base64url text) become what `navigator.credentials` takes, and its answer goes back as JSON. */

/** `+`/`/` become `-`/`_` and the padding goes. */
export function bytesToB64url(data: ArrayBuffer | ArrayBufferView): string {
  const bytes = data instanceof ArrayBuffer ? new Uint8Array(data) : new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
  let binary = '';
  for (const b of bytes) binary += String.fromCharCode(b);
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

export function b64urlToBytes(text: string) {
  const plain = text.replace(/-/g, '+').replace(/_/g, '/');
  const binary = atob(plain + '='.repeat((4 - (plain.length % 4)) % 4));
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}

type Descriptor = { type: string; id: string; transports?: string[] };
export type CreationOptionsJson = {
  rp: { id?: string; name: string }; user: { id: string; name: string; displayName: string }; challenge: string;
  pubKeyCredParams: { type: string; alg: number }[]; excludeCredentials?: Descriptor[];
} & Record<string, unknown>;
export type RequestOptionsJson = { challenge: string; allowCredentials?: Descriptor[] } & Record<string, unknown>;

type Native = { parseCreationOptionsFromJSON?: (o: unknown) => PublicKeyCredentialCreationOptions; parseRequestOptionsFromJSON?: (o: unknown) => PublicKeyCredentialRequestOptions };
const native = (): Native | null => (typeof PublicKeyCredential === 'undefined' ? null : (PublicKeyCredential as unknown as Native));
const parse = <T,>(json: string | T): T => (typeof json === 'string' ? (JSON.parse(json) as T) : json);
const descriptors = (list: Descriptor[] | undefined) => list?.map((d) => ({ ...d, id: b64urlToBytes(d.id) })) as PublicKeyCredentialDescriptor[] | undefined;

/** The options for adding a passkey. Uses the browser's own reader when it has one. */
export function toCreateOptions(json: string | CreationOptionsJson): PublicKeyCredentialCreationOptions {
  const o = parse<CreationOptionsJson>(json);
  const fn = native()?.parseCreationOptionsFromJSON;
  if (fn) return fn.call(PublicKeyCredential, o);
  const { excludeCredentials, ...rest } = o;
  return {
    ...rest, challenge: b64urlToBytes(o.challenge), user: { ...o.user, id: b64urlToBytes(o.user.id) },
    ...(excludeCredentials ? { excludeCredentials: descriptors(excludeCredentials) } : {}),
  } as unknown as PublicKeyCredentialCreationOptions;
}

/** The options for signing in with a passkey (no list of passkeys: the browser finds the person's own). */
export function toRequestOptions(json: string | RequestOptionsJson): PublicKeyCredentialRequestOptions {
  const o = parse<RequestOptionsJson>(json);
  const fn = native()?.parseRequestOptionsFromJSON;
  if (fn) return fn.call(PublicKeyCredential, o);
  const { allowCredentials, ...rest } = o;
  return { ...rest, challenge: b64urlToBytes(o.challenge), ...(allowCredentials ? { allowCredentials: descriptors(allowCredentials) } : {}) } as unknown as PublicKeyCredentialRequestOptions;
}

/** What the browser made, as the JSON the server reads (base64url). A browser that has `toJSON` writes it itself. */
export function credentialToJson(cred: PublicKeyCredential): unknown {
  if (typeof (cred as { toJSON?: unknown }).toJSON === 'function') return cred.toJSON();
  const r = cred.response as AuthenticatorResponse & Partial<AuthenticatorAttestationResponse & AuthenticatorAssertionResponse>;
  const response: Record<string, unknown> = { clientDataJSON: bytesToB64url(r.clientDataJSON) };
  if (r.attestationObject) {
    response.attestationObject = bytesToB64url(r.attestationObject);
    if (typeof r.getTransports === 'function') response.transports = r.getTransports();
  } else {
    response.authenticatorData = bytesToB64url(r.authenticatorData!);
    response.signature = bytesToB64url(r.signature!);
    if (r.userHandle) response.userHandle = bytesToB64url(r.userHandle);
  }
  return {
    id: cred.id, rawId: bytesToB64url(cred.rawId), type: cred.type, authenticatorAttachment: cred.authenticatorAttachment ?? undefined,
    clientExtensionResults: cred.getClientExtensionResults(), response,
  };
}

/** Whether this browser can do passkeys at all. */
export const webAuthnAvailable = () =>
  typeof window !== 'undefined' && typeof window.PublicKeyCredential !== 'undefined' && typeof navigator !== 'undefined' && typeof navigator.credentials?.get === 'function';

/** The person closed or refused the browser's passkey prompt (or it timed out): not a failure to report. */
export const passkeyDeclined = (e: unknown) => e instanceof DOMException && (e.name === 'NotAllowedError' || e.name === 'AbortError');
