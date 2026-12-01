import { NO_CONNECTION, OPERATOR_SIGNED_OUT, OperatorApiError } from './api';

/** Links are asked for this many parts at a time (a signed link can run out with the server's credentials), and this many parts travel at once. */
export const LINK_GROUP = 10;
export const PARALLEL_PARTS = 3;
/** A part that fails is sent again up to this many times, so the fourth failure ends the upload. */
export const PART_RETRIES = 3;

type Options = { onProgress(p: number): void; signal?: AbortSignal; fetcher?: typeof fetch };

const aborted = () => new DOMException('The upload was cancelled.', 'AbortError');

/** A refused call as the console's API error: the server's problem title when it sent one. */
async function refused(res: Response): Promise<OperatorApiError> {
  let title: string | undefined;
  try { title = ((await res.json()) as { title?: string }).title; } catch { /* not JSON */ }
  if (res.status === 401 && typeof window !== 'undefined') window.dispatchEvent(new Event(OPERATOR_SIGNED_OUT));
  return new OperatorApiError(res.status, title ?? `Request failed (${res.status})`);
}

/** Whether a part link points at this app (it needs the console's cookie) rather than at the imports bucket (which must get none). */
const sameOrigin = (url: string) => url.startsWith('/') || (typeof location !== 'undefined' && url.startsWith(`${location.origin}/`));

/**
 * Sends a SQL Server backup for a client: starts the upload, then sends the file in parts straight to the imports bucket (or, on disk, through the app),
 * and completes it. Links come 10 at a time; 3 parts travel at once; a failed part is sent again up to 3 times (with a fresh link when the old one was
 * refused as expired). `onProgress` gets 0 to 1 as bytes are sent. Rejects with the server's own words, or with an AbortError when cancelled.
 */
export async function uploadBackup(file: Blob & { name: string }, clientId: string, opts: Options): Promise<void> {
  const fetcher = opts.fetcher ?? fetch.bind(globalThis);
  const { signal } = opts;
  const base = `/api/operator/clients/${clientId}/data-import`;
  const call = async <T>(path: string, method: string, json?: unknown): Promise<T> => {
    if (signal?.aborted) throw aborted();
    let res: Response;
    try {
      res = await fetcher(`${base}${path}`, {
        method, signal, credentials: 'same-origin', headers: { Accept: 'application/json', ...(json !== undefined ? { 'Content-Type': 'application/json' } : {}) },
        body: json !== undefined ? JSON.stringify(json) : undefined,
      });
    } catch (e) { throw signal?.aborted ? aborted() : e instanceof OperatorApiError ? e : new OperatorApiError(0, NO_CONNECTION); }
    if (!res.ok) throw await refused(res);
    return (await res.json()) as T;
  };

  const started = await call<{ backupId: string; partSize: number; parts: number }>('/backup', 'POST', { fileName: file.name, bytes: file.size });
  const { backupId, partSize, parts } = started;
  const links = (numbers: number[]) => call<{ urls: string[] }>(`/backup/${backupId}/parts`, 'POST', { numbers }).then((r) => r.urls);

  const etags: string[] = new Array(parts);
  let sent = 0;
  opts.onProgress(0);

  const sendPart = async (n: number, firstLink: string) => {
    const body = file.slice((n - 1) * partSize, Math.min(n * partSize, file.size));
    let url = firstLink;
    for (let attempt = 0; ; attempt++) {
      if (signal?.aborted) throw aborted();
      let failure: OperatorApiError;
      try {
        const res = await fetcher(url, { method: 'PUT', body, signal, credentials: sameOrigin(url) ? 'same-origin' : 'omit' });
        if (res.ok) {
          const tag = res.headers.get('ETag');
          if (!tag) throw new OperatorApiError(res.status, "The upload store didn't return a checksum for a part. Tell CWorks support.");
          etags[n - 1] = tag; sent += body.size; opts.onProgress(file.size === 0 ? 1 : sent / file.size);
          return;
        }
        failure = await refused(res);
      } catch (e) {
        if (signal?.aborted) throw aborted();
        failure = e instanceof OperatorApiError ? e : new OperatorApiError(0, NO_CONNECTION);
      }
      if (attempt >= PART_RETRIES) throw failure;
      if (failure.status === 403) url = (await links([n]))[0]; // the signed link ran out
    }
  };

  for (let from = 1; from <= parts; from += LINK_GROUP) {
    const numbers = Array.from({ length: Math.min(LINK_GROUP, parts - from + 1) }, (_, i) => from + i);
    const urls = await links(numbers);
    const queue = numbers.map((n, i) => ({ n, url: urls[i] }));
    let failed: unknown = null;
    const worker = async () => {
      for (let next = queue.shift(); next && failed === null; next = queue.shift()) {
        try { await sendPart(next.n, next.url); } catch (e) { failed = failed ?? e; }
      }
    };
    await Promise.all(Array.from({ length: Math.min(PARALLEL_PARTS, queue.length) }, worker));
    if (failed !== null) throw failed;
  }
  await call(`/backup/${backupId}/complete`, 'POST', { parts: etags.map((eTag, i) => ({ number: i + 1, eTag })) });
  opts.onProgress(1);
}
