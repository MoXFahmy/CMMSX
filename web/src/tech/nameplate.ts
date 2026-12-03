import i18n from '@/i18n';
import type { NameplateReadingView, NameplateSaveInput } from '@/api/types';
import { isWorking } from '@/components/nameplate/review';
import { SignedOut } from './api';
import type { QueuedChange } from './outbox';
import type { SentChange } from './overlay';
import type { TechJob, TechPlaces } from './types';

/**
 * Nameplate readings on the phone (0.32.0). A press is its photos and then one "read" change, queued together under the phone's own id
 * for the reading (readingClientId), so it works without signal: the photos and the read go when there is signal (the outbox never sends
 * the read before its photos), the server reads them, and the phone fetches the person's waiting readings with the jobs. Saving the
 * checked values, trying a failed reading again and discarding one are queued changes too. Pure logic: queueing, matching what the
 * server lists with what is still on the phone, and the notices; the pages and useTech only call these.
 */

/** A reading takes 1 to 3 photos. */
export const MAX_PHOTOS = 3;

/** A change to queue, with its photo if it has one (useTech's addAll). */
export type NewChange = { type: string; workOrderId?: string; payload: unknown; file?: { blob: Blob; fileName: string } };
/** Queues changes in order, numbered together. */
export type Queue = (items: NewChange[]) => Promise<void>;

/** Queues a press: one change per photo, then the read, all under one new readingClientId (returned). 0 or more than 3 photos are refused first. */
export async function queueReading(assetId: string, photos: Blob[], queue: Queue, newId: () => string = () => crypto.randomUUID()): Promise<string> {
  if (photos.length < 1 || photos.length > MAX_PHOTOS) throw new Error(i18n.t('nameplate.tooMany'));
  const readingClientId = newId();
  await queue([
    ...photos.map((blob, i): NewChange => ({
      type: 'nameplate.photo', payload: { kind: 'nameplate', assetId, readingClientId }, file: { blob, fileName: `nameplate-${i + 1}.jpg` },
    })),
    { type: 'nameplate.read', payload: { readingClientId, assetId } },
  ]);
  return readingClientId;
}

type Target = Pick<NameplateReadingView, 'id' | 'assetId'>;

/** Queues the checked values of a reading (the asset rides along for the Sync page; the server goes by the reading). */
export async function queueSave(reading: Target, body: NameplateSaveInput, queue: Queue): Promise<void> {
  await queue([{ type: 'nameplate.save', payload: { readingId: reading.id, assetId: reading.assetId, values: body.values, alsoOnPlate: body.alsoOnPlate } }]);
}

/** Queues "try again" for a failed reading (ruling R35). */
export async function queueRetry(reading: Target, queue: Queue): Promise<void> {
  await queue([{ type: 'nameplate.retry', payload: { readingId: reading.id, assetId: reading.assetId } }]);
}

/** Queues discarding a reading and its photos (ruling R35). */
export async function queueDiscard(reading: Target, queue: Queue): Promise<void> {
  await queue([{ type: 'nameplate.discard', payload: { readingId: reading.id, assetId: reading.assetId } }]);
}

const finished = (r: NameplateReadingView) => r.status === 'Ready' || r.status === 'Failed';
/** A reading is told once per outcome: a failed reading tried again and then ready is told again. */
const noticeKey = (r: NameplateReadingView) => `${r.id}:${r.status}`;

/** The readings to tell the person about: ready to check or failed, and not told yet. */
export function newlyReady(readings: NameplateReadingView[], seen: Set<string>): NameplateReadingView[] {
  return readings.filter((r) => finished(r) && !seen.has(noticeKey(r)));
}

/** What has been told, once the notices for this list are shown: only readings still listed are kept. */
export function nextSeen(readings: NameplateReadingView[]): string[] {
  return readings.filter(finished).map(noticeKey);
}

// Kept in the phone's meta store with the other small things (wipeCopy in store.ts deletes both).
const listKey = (userId: string) => `nameplate:${userId}`;
const seenKey = (userId: string) => `nameplateSeen:${userId}`;

export type SyncDeps = {
  fetch: () => Promise<NameplateReadingView[] | null>;
  getMeta: <T>(key: string) => Promise<T | undefined>;
  setMeta: (key: string, value: unknown) => Promise<void>;
};

/**
 * Fetches my waiting readings, keeps them for an offline start, and says which to tell about (each once, remembered on the phone).
 * Null from an older server: the phone keeps what it has.
 */
export async function syncReadings(userId: string, deps: SyncDeps): Promise<{ readings: NameplateReadingView[]; notice: NameplateReadingView[] } | null> {
  const readings = await deps.fetch();
  if (!readings) return null;
  await deps.setMeta(listKey(userId), readings);
  const notice = newlyReady(readings, new Set((await deps.getMeta<string[]>(seenKey(userId))) ?? []));
  await deps.setMeta(seenKey(userId), nextSeen(readings));
  return { readings, notice };
}

/**
 * What a failed readings sync means. An ended sign-in is handled as everywhere; anything else (no signal, a slow or lost answer, a
 * server error) is only tried again on the next poll or refresh. It never marks the phone offline: a poll runs every few seconds while
 * a reading is being read, and whether the phone is online is decided by the refresh's own calls.
 */
export function syncFailure(e: unknown): 'signedOut' | 'tryAgain' {
  return e instanceof SignedOut ? 'signedOut' : 'tryAgain';
}

/** My readings as last fetched (an offline start). */
export async function savedReadings(userId: string, getMeta: SyncDeps['getMeta']): Promise<NameplateReadingView[]> {
  return (await getMeta<NameplateReadingView[]>(listKey(userId))) ?? [];
}

/**
 * What the phone shows for a reading. waiting: on the phone, not sent yet; working: sent, being read; ready: to check (has a proposal);
 * empty: read, nothing to fill in; failed: the server couldn't read it; refused: the press itself (or one of its photos) was refused;
 * saving / discarding: the person's answer is waiting to be sent or not yet in the list.
 */
export type PhoneState = 'waiting' | 'working' | 'ready' | 'empty' | 'failed' | 'refused' | 'saving' | 'discarding';
export type PhoneReading = {
  /** The page's id: the server's id once listed, else the press's readingClientId. */
  key: string;
  clientId?: string;
  assetId: string;
  state: PhoneState;
  createdAt: string;
  /** The server's reading, once listed. */
  reading?: NameplateReadingView;
  /** Refused: why. Listed: the message of a refused save, retry or discard of it. */
  message?: string;
};

const pressOf = (c: QueuedChange) => (c.payload as { readingClientId?: string } | null)?.readingClientId;
const targetOf = (c: QueuedChange) => (c.payload as { readingId?: string } | null)?.readingId;
const answers = new Set(['nameplate.save', 'nameplate.retry', 'nameplate.discard']);

/** The refused answers (save, retry, discard) to a reading: replaced when the person answers again. */
export function refusedFor(queue: QueuedChange[], readingId: string): QueuedChange[] {
  return queue.filter((c) => c.state === 'failed' && answers.has(c.type) && targetOf(c) === readingId);
}

/**
 * My readings as the phone shows them (ruling R25): the server's list, matched to the presses on the phone by the press's own id
 * (`clientId`). A press the server doesn't list yet is the phone's (waiting, being read, or refused); once listed, the server's state
 * wins, except that an answer still on the phone (save, discard, retry) shows as such. `sent`: changes sent since the list was fetched.
 */
export function phoneReadings(server: NameplateReadingView[], queue: QueuedChange[], sent: SentChange[]): PhoneReading[] {
  const out: PhoneReading[] = [];
  const pending = [...queue.filter((c) => c.state !== 'failed'), ...sent];
  for (const r of server) {
    const mine = pending.filter((c) => targetOf(c) === r.id);
    const has = (type: string) => mine.some((c) => c.type === type);
    const retryOnPhone = queue.some((c) => c.type === 'nameplate.retry' && c.state !== 'failed' && targetOf(c) === r.id);
    let state: PhoneState;
    if (has('nameplate.discard')) state = 'discarding';
    else if (has('nameplate.save')) state = 'saving';
    else if (r.status === 'Failed' && has('nameplate.retry')) state = retryOnPhone ? 'waiting' : 'working';
    else if (isWorking(r.status)) state = 'working';
    else if (r.status === 'Ready') state = r.proposal ? 'ready' : 'empty';
    else if (r.status === 'Failed') state = 'failed';
    else continue; // never listed (draft, saved, discarded)
    const refused = refusedFor(queue, r.id).sort((a, b) => b.seq - a.seq)[0];
    out.push({ key: r.id, clientId: r.clientId ?? undefined, assetId: r.assetId, state, createdAt: r.createdAt, reading: r, message: refused?.message });
  }

  const listed = new Set(server.map((r) => r.clientId).filter((x): x is string => !!x));
  const done = new Set<string>();
  for (const c of [...queue, ...sent].filter((x) => x.type === 'nameplate.read')) {
    const press = pressOf(c);
    if (!press || listed.has(press) || done.has(press)) continue;
    done.add(press);
    const read = queue.find((x) => x.type === 'nameplate.read' && pressOf(x) === press);
    // A refused photo holds its read (the outbox never sends a read before its photos): the photo's reason is the press's.
    const photo = queue.find((x) => x.type === 'nameplate.photo' && x.state === 'failed' && pressOf(x) === press);
    let state: PhoneState = 'waiting';
    let message: string | undefined;
    if (!read) state = 'working'; // sent: the server lists it on the next fetch
    else if (read.state === 'failed') { state = 'refused'; message = read.message; }
    else if (photo) { state = 'refused'; message = photo.message; }
    out.push({ key: press, clientId: press, assetId: (c.payload as { assetId?: string } | null)?.assetId ?? '', state, createdAt: c.at, message });
  }
  return out.sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt));
}

/** The Day page's "Nameplates to check": ready (with or without values) and failed readings. */
export function toCheck(list: PhoneReading[]): PhoneReading[] {
  return list.filter((r) => r.state === 'ready' || r.state === 'empty' || r.state === 'failed');
}

/** One reading by the page's id: the server's id, or the press's id (a link made at Send keeps working once the server lists it). */
export function findReading(list: PhoneReading[], id: string): PhoneReading | undefined {
  return list.find((r) => r.key === id || r.clientId === id);
}

/** The asset's number as the phone knows it (its places, or a job's asset). */
export function assetLabel(assetId: string, places?: TechPlaces, jobs?: TechJob[]): string | undefined {
  return places?.assets.find((a) => a.id === assetId)?.assetNumber ?? jobs?.find((j) => j.asset?.id === assetId)?.asset?.assetNumber;
}

/** The notice for a reading that is ready or failed. */
export function noticeText(r: NameplateReadingView, asset: string | undefined): string {
  if (r.status === 'Failed') return asset ? i18n.t('nameplate.failedNotice', { asset }) : i18n.t('nameplate.failedBanner');
  return asset ? i18n.t('nameplate.readyToCheck', { asset }) : i18n.t('nameplate.waiting');
}

/** A reading's state in a few words, for the lists. */
export function stateText(r: PhoneReading, online: boolean): string {
  switch (r.state) {
    case 'waiting': return online ? i18n.t('nameplate.reading') : i18n.t('techNameplate.willRead');
    case 'working': return i18n.t('nameplate.reading');
    case 'ready':
    case 'empty': return i18n.t('techNameplate.readyToCheck');
    case 'failed': return i18n.t('nameplate.failedTitle');
    case 'refused': return r.message ?? i18n.t('techNameplate.refused');
    case 'saving': return i18n.t('techNameplate.savedWaiting');
    case 'discarding': return i18n.t('techNameplate.discardedWaiting');
  }
}
