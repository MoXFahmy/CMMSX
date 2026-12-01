import { proofOf } from '../auth/twoStep';
import { toCreateOptions, type CreationOptionsJson } from '../auth/webauthn';
import { credentialToJson } from '../auth/webauthn';

/** The calls a step makes, so the order of what happens can be tested. */
export type Io = { post: <T>(path: string, body: unknown) => Promise<T> };

/**
 * Asks for a new authenticator secret. A proof the server accepted is spent (a code works once): `onProofSpent` runs as soon as it answers, so
 * a retry doesn't send it again and count a failure.
 */
export async function startAuthenticator<T>(base: string, proof: string, io: Io, onProofSpent: () => void): Promise<T> {
  const setup = await io.post<T>(base + '/authenticator/start', proofOf(proof));
  onProofSpent();
  return setup;
}

/**
 * Adding a passkey: the options call checks the password and spends the proof; only then does the browser ask for the passkey. If that is
 * closed or fails, the proof is already cleared (<paramref name="onProofSpent"/>) so the retry asks for a new one rather than re-sending it.
 */
export async function addPasskey(
  a: { name: string; password: string; proof: string; nameRule: string; declined: string },
  io: Io & { create: (options: PublicKeyCredentialCreationOptions) => Promise<Credential | null>; isDeclined: (e: unknown) => boolean },
  onProofSpent: () => void,
): Promise<string> {
  const clean = a.name.trim();
  if (!clean || clean.length > 60) throw new Error(a.nameRule);
  const options = await io.post<CreationOptionsJson>('/auth/me/passkeys/options', { password: a.password, ...proofOf(a.proof) });
  onProofSpent();
  let cred: Credential | null;
  try { cred = await io.create(toCreateOptions(options)); }
  catch (e) { if (io.isDeclined(e)) throw new Error(a.declined); throw e; }
  if (!cred) throw new Error(a.declined);
  await io.post('/auth/me/passkeys', { credentialJson: JSON.stringify(credentialToJson(cred as PublicKeyCredential)), name: clean });
  return clean;
}
