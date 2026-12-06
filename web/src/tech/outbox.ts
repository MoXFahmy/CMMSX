/**
 * The technician's queue of changes made on the phone (with or without signal) and the loop that sends them. Pure logic:
 * storage and the network are passed in, so it is unit-tested (outbox.test.ts) and IndexedDB lives in store.ts.
 *
 * Rules: oldest first; a change the server took is removed; one it refused stays as "failed" with the reason until the
 * technician retries or discards it; a network or server error stops the loop and backs off (a change the server fails on
 * 5 times is set aside as failed, so it can't hold up the rest); a signed-out or "someone else is signed in" answer stops
 * the loop and touches nothing; only the signed-in user's changes are ever sent. A read-only subscription (0.29.4) stops the loop the
 * same way: the changes stay waiting, with their tries, and go out after renewal.
 *
 * A nameplate reading (0.32.0) is its photos and then one "read" change: the read is never sent while a photo of the same press is
 * still on the phone (waiting, retrying or refused), so a refused photo holds its read until it is retried or discarded.
 */

export type QueuedChange = {
  /** The id the server uses to apply the change once, even if it is sent twice. */
  clientId: string;
  /** Who made it: it is only ever sent while this user is signed in. */
  userId: string;
  /** Order of entry. */
  seq: number;
  /** When the technician made it (ISO). */
  at: string;
  type: string;
  workOrderId?: string;
  payload: unknown;
  /** A photo or signature kept with the change (files store). */
  fileKey?: string;
  state: 'waiting' | 'sending' | 'failed';
  message?: string;
  code?: string;
  tries: number;
  nextTryAt?: number;
};

/** The lock changes (0.40.0): put a lock on, check it, take it off. Each carries `{ isolationId }`, the first also `{ lockNumber }`. */
export type LockoutType = 'lockout.apply' | 'lockout.verify' | 'lockout.remove';
/** The purpose a signature file carries when it signs off the job's removed locks (0.40.0). */
export const SIGN_OFF_PURPOSE = 'isolations-removed';
/** The file name of that signature's picture: on the server copy it is how the lock sign-off is told from the job's completion signatures. */
export const SIGN_OFF_FILE = 'signature-locks.png';

export interface OutboxStore {
  list(userId: string): Promise<QueuedChange[]>;
  put(c: QueuedChange): Promise<void>;
  remove(clientId: string): Promise<void>;
  file(key: string): Promise<Blob | undefined>;
  removeFile(key: string): Promise<void>;
}

export type SendResult =
  | { kind: 'done'; message?: string }
  | { kind: 'rejected'; message: string; code?: string }
  /** timedOut: a file upload got no answer in time (there is some signal, too slow for the file). */
  | { kind: 'retry'; serverError?: boolean; timedOut?: boolean }
  | { kind: 'signedOut'; revoked: boolean; passwordExpired?: boolean }
  /** The change was made by someone other than who is signed in now: keep it for its owner. */
  | { kind: 'otherUser' }
  /** The organization's subscription is read-only (0.29.4): the server refuses every change until it is renewed. Keep it, as it is. */
  | { kind: 'paused' };

/**
 * stoppedBy: 'retry' = a send just failed (no signal); 'serverError' = the server failed (there is signal); 'backoff' = only
 * waiting for the next try; 'signedOut' = sign in again; 'otherUser' = someone else is signed in now; 'paused' = the subscription is
 * read-only, so the changes wait on the phone until it is renewed.
 */
export type DrainResult = { sent: number; failed: number; stoppedBy?: 'retry' | 'serverError' | 'backoff' | 'signedOut' | 'otherUser' | 'paused' };

/** A change the server fails on this many times in a row is set aside as failed (Retry or Discard on the Sync page). */
export const SERVER_TRIES = 5;

/**
 * A video or document whose upload times out this many times is set aside (Retry or Discard on the Sync page), so the
 * changes queued after it aren't held up until there is Wi-Fi.
 */
export const FILE_TRIES = 3;

/** Wait before the next try: 5 s, 10 s, 20 s … at most 5 minutes. */
export const backoffMs = (tries: number) => Math.min(5_000 * 2 ** tries, 300_000);

export async function drain(
  store: OutboxStore,
  userId: string,
  send: (c: QueuedChange, file?: Blob) => Promise<SendResult>,
  now: () => number,
  onNote?: (c: QueuedChange, message: string) => void,
  options: { ignoreBackoff?: boolean; onSent?: (c: QueuedChange) => void } = {},
): Promise<DrainResult> {
  const queue = (await store.list(userId)).filter((c) => c.userId === userId).sort((a, b) => a.seq - b.seq);
  /** What is still on the phone: a read waits while any of its photos is here. */
  let left = queue;
  let sent = 0;
  let failed = 0;
  for (const c of queue) {
    if (c.state === 'failed') { failed++; continue; }
    if (waitsForPhotos(c, left)) continue;
    // Signal came back, or the technician asked: send now instead of sitting out the wait.
    if (!options.ignoreBackoff && c.nextTryAt !== undefined && c.nextTryAt > now()) return { sent, failed, stoppedBy: 'backoff' };
    const file = c.fileKey ? await store.file(c.fileKey) : undefined;
    await store.put({ ...c, state: 'sending' });
    const r = await send(c, file);
    switch (r.kind) {
      case 'done':
        await store.remove(c.clientId);
        left = left.filter((x) => x.clientId !== c.clientId);
        if (c.fileKey) await store.removeFile(c.fileKey);
        if (r.message) onNote?.(c, r.message);
        options.onSent?.(c);
        sent++;
        break;
      case 'rejected':
        await store.put({ ...c, state: 'failed', message: r.message, code: r.code });
        failed++;
        break;
      case 'retry':
        if (r.serverError && c.tries + 1 >= SERVER_TRIES) {
          await store.put({ ...c, state: 'failed', tries: c.tries + 1, nextTryAt: undefined, code: 'serverError',
            message: `The server couldn't save this change (it failed ${SERVER_TRIES} times). Retry later, or discard it.` });
          failed++;
          break;
        }
        if (r.timedOut && (c.payload as { kind?: string } | null)?.kind === 'file' && c.tries + 1 >= FILE_TRIES) {
          await store.put({ ...c, state: 'failed', tries: c.tries + 1, nextTryAt: undefined, code: 'tooSlow',
            message: `This file didn't get through on this connection (${FILE_TRIES} tries). Retry on Wi-Fi, or discard it.` });
          failed++;
          break;
        }
        await store.put({ ...c, state: 'waiting', tries: c.tries + 1, nextTryAt: now() + backoffMs(c.tries) });
        return { sent, failed, stoppedBy: r.serverError ? 'serverError' : 'retry' };
      case 'signedOut':
      case 'otherUser':
      case 'paused':
        // Nothing is lost or counted against the change: it goes back as it was, and nothing after it is sent.
        await store.put({ ...c, state: 'waiting' });
        return { sent, failed, stoppedBy: r.kind };
    }
  }
  return { sent, failed };
}

/** A nameplate reading's "read" change while a photo of the same press is still queued (in any state): it goes after them. */
export function waitsForPhotos(c: QueuedChange, queue: QueuedChange[]): boolean {
  if (c.type !== 'nameplate.read') return false;
  const press = (c.payload as { readingClientId?: string } | null)?.readingClientId;
  return !!press && queue.some((x) => x.type === 'nameplate.photo' && (x.payload as { readingClientId?: string } | null)?.readingClientId === press);
}

/**
 * Puts a change that couldn't be sent back in the queue, in its place; `force` applies it over a newer change (a checklist
 * conflict). It gets a new id: the server keeps its answer per id (so a repeat isn't applied twice), and the refused
 * attempt applied nothing, so the old id would only get the old answer back.
 */
export function retryNow(c: QueuedChange, force: boolean, newClientId: string): QueuedChange {
  const payload = force ? { ...(c.payload as object), force: true } : c.payload;
  return { ...c, clientId: newClientId, payload, state: 'waiting', tries: 0, message: undefined, code: undefined, nextTryAt: undefined };
}
