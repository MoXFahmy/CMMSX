import { describe, expect, it } from 'vitest';
import { OperatorApiError } from './api';
import { uploadBackup } from './backupUpload';

type Call = { method: string; url: string; body?: unknown; credentials?: string };

/** A fake server for the upload: records every call; `failPut(n, attempt)` decides which part PUTs fail (with a status and an optional problem title). */
function fake(parts: number, opts: { failPut?: (n: number, attempt: number) => { status: number; title?: string } | null; onPut?: (n: number) => void } = {}) {
  const calls: Call[] = [];
  const attempts = new Map<number, number>();
  const completes: unknown[] = [];
  const fetcher = (async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    const json = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
    calls.push({ method, url, body: json ?? init?.body, credentials: init?.credentials });
    const reply = (o: unknown, status = 200) => new Response(JSON.stringify(o), { status, headers: { 'Content-Type': 'application/json' } });
    if (url.endsWith('/data-import/backup') && method === 'POST') return reply({ backupId: 'b1', uploadId: 'u1', partSize: 4, parts });
    if (url.endsWith('/parts') && method === 'POST') return reply({ urls: (json.numbers as number[]).map((n) => (n % 2 === 0 ? `https://bucket.s3.example/part/${n}` : `/api/operator/clients/c1/data-import/backup/b1/parts/${n}`)) });
    if (url.endsWith('/complete') && method === 'POST') { completes.push(json); return reply({ ok: true }); }
    const m = url.match(/\/part\/(\d+)$|\/parts\/(\d+)$/);
    if (m && method === 'PUT') {
      const n = Number(m[1] ?? m[2]);
      const attempt = (attempts.get(n) ?? 0) + 1; attempts.set(n, attempt);
      opts.onPut?.(n);
      const fail = opts.failPut?.(n, attempt);
      if (fail) return new Response(fail.title ? JSON.stringify({ title: fail.title }) : '', { status: fail.status, headers: fail.title ? { 'Content-Type': 'application/json' } : {} });
      return new Response('', { status: 200, headers: { ETag: `"etag-${n}"` } });
    }
    return new Response('?', { status: 500 });
  }) as typeof fetch;
  return { fetcher, calls, completes, attempts };
}

const file = (bytes: number) => Object.assign(new Blob([new Uint8Array(bytes)]), { name: 'MEG.bak' });

describe('uploadBackup', () => {
  it('retries a failed part once, completes with the ETags in order and ends at progress 1', async () => {
    const f = fake(3, { failPut: (n, attempt) => (n === 2 && attempt === 1 ? { status: 500 } : null) });
    const progress: number[] = [];
    await uploadBackup(file(10), 'c1', { onProgress: (p) => progress.push(p), fetcher: f.fetcher });
    expect(f.completes).toEqual([{ parts: [{ number: 1, eTag: '"etag-1"' }, { number: 2, eTag: '"etag-2"' }, { number: 3, eTag: '"etag-3"' }] }]);
    expect(progress[progress.length - 1]).toBe(1);
    expect(progress.every((p, i) => i === 0 || p >= progress[i - 1])).toBe(true);
    expect(f.attempts.get(2)).toBe(2);
  });

  it('starts with the file name and size, and asks for links in groups of 10', async () => {
    const f = fake(23);
    await uploadBackup(file(90), 'c1', { onProgress: () => {}, fetcher: f.fetcher });
    expect(f.calls[0]).toMatchObject({ method: 'POST', url: '/api/operator/clients/c1/data-import/backup', body: { fileName: 'MEG.bak', bytes: 90 } });
    const asked = f.calls.filter((c) => c.url.endsWith('/parts') && c.method === 'POST').map((c) => (c.body as { numbers: number[] }).numbers.length);
    expect(asked).toEqual([10, 10, 3]);
  });

  it('sends the console cookie only to same-origin links, and nothing else to the bucket', async () => {
    const f = fake(2);
    await uploadBackup(file(8), 'c1', { onProgress: () => {}, fetcher: f.fetcher });
    const puts = f.calls.filter((c) => c.method === 'PUT');
    expect(puts.find((c) => c.url.startsWith('https://'))?.credentials).toBe('omit');
    expect(puts.find((c) => c.url.startsWith('/api/'))?.credentials).toBe('same-origin');
  });

  it('gives up after a part fails four times, with the server\'s title', async () => {
    const f = fake(3, { failPut: (n) => (n === 1 ? { status: 400, title: 'The upload couldn\'t be finished: a part is missing or changed. Send the file again.' } : null) });
    const err = await uploadBackup(file(10), 'c1', { onProgress: () => {}, fetcher: f.fetcher }).then(() => null, (e) => e);
    expect(err).toBeInstanceOf(OperatorApiError);
    expect((err as Error).message).toMatch(/a part is missing or changed/);
    expect(f.attempts.get(1)).toBe(4);
    expect(f.completes).toEqual([]);
  });

  it('stops sending parts when aborted', async () => {
    const ctrl = new AbortController();
    const f = fake(8, { onPut: (n) => { if (n === 2) ctrl.abort(); } });
    const err = await uploadBackup(file(30), 'c1', { onProgress: () => {}, signal: ctrl.signal, fetcher: f.fetcher }).then(() => null, (e) => e);
    expect(err).toBeTruthy();
    const sent = f.calls.filter((c) => c.method === 'PUT').length;
    expect(sent).toBeLessThan(8);
    expect(f.completes).toEqual([]);
  });

  it('refuses a refused start with the server\'s title', async () => {
    const fetcher = (async () => new Response(JSON.stringify({ title: 'Choose a SQL Server backup (.bak) of up to 15 GB.' }), { status: 400, headers: { 'Content-Type': 'application/json' } })) as typeof fetch;
    await expect(uploadBackup(file(10), 'c1', { onProgress: () => {}, fetcher })).rejects.toThrow('Choose a SQL Server backup (.bak) of up to 15 GB.');
  });
});
