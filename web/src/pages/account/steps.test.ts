import { describe, expect, it } from 'vitest';
import { addPasskey, startAuthenticator } from './steps';

const options = { rp: { name: 'CMX' }, user: { id: 'AQID', name: 'a', displayName: 'A' }, challenge: 'BAUG', pubKeyCredParams: [] };
const text = { nameRule: 'name', declined: 'declined' };

describe('a proof the server accepted is not sent again (0.30.0)', () => {
  it('adding a passkey: the proof is cleared once the options came, even when the browser prompt is closed', async () => {
    const calls: string[] = [];
    const io = {
      post: async <T,>(path: string) => { calls.push(path); return options as T; },
      create: async () => { throw new DOMException('closed', 'NotAllowedError'); },
      isDeclined: (e: unknown) => e instanceof DOMException,
    };
    let spent = 0;
    await expect(addPasskey({ name: 'Mac', password: 'pw', proof: '123456', ...text }, io, () => { spent++; })).rejects.toThrow('declined');
    expect(calls).toEqual(['/auth/me/passkeys/options']);
    expect(spent).toBe(1);
  });

  it('adding a passkey: a refused proof is not cleared (the person corrects it)', async () => {
    let spent = 0;
    const io = { post: async () => { throw new Error("That code didn't work."); }, create: async () => null, isDeclined: () => false };
    await expect(addPasskey({ name: 'Mac', password: 'pw', proof: '123456', ...text }, io as never, () => { spent++; })).rejects.toThrow("That code didn't work.");
    expect(spent).toBe(0);
  });

  it('adding a passkey: a bad name is refused before anything is sent', async () => {
    const sent: string[] = [];
    const io = { post: async (p: string) => { sent.push(p); return {}; }, create: async () => null, isDeclined: () => false };
    await expect(addPasskey({ name: '  ', password: 'pw', proof: '1', ...text }, io as never, () => {})).rejects.toThrow('name');
    expect(sent).toEqual([]);
  });

  it('starting the authenticator: cleared once the secret came, kept when refused', async () => {
    let spent = 0;
    const ok = await startAuthenticator<{ secret: string }>('/auth/me/two-step', '123456', { post: async <T,>() => ({ secret: 'S' }) as T }, () => { spent++; });
    expect(ok.secret).toBe('S');
    expect(spent).toBe(1);
    await expect(startAuthenticator('/x', '1', { post: async () => { throw new Error('no'); } }, () => { spent++; })).rejects.toThrow('no');
    expect(spent).toBe(1);
  });
});
