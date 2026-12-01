import { describe, expect, it } from 'vitest';
import { bytesToB64url, b64urlToBytes, credentialToJson, toCreateOptions, toRequestOptions } from './webauthn';

const bytes = (...n: number[]) => new Uint8Array(n);

describe('base64url', () => {
  it('round-trips every byte value, with no padding, + or /', () => {
    const all = new Uint8Array(256).map((_, i) => i);
    const text = bytesToB64url(all);
    expect(text).not.toMatch(/[+/=]/);
    expect([...b64urlToBytes(text)]).toEqual([...all]);
  });
  it('reads the usual cases', () => {
    expect(bytesToB64url(bytes(251, 255, 254))).toBe('-__-');
    expect([...b64urlToBytes('-__-')]).toEqual([251, 255, 254]);
    expect([...b64urlToBytes('AQID')]).toEqual([1, 2, 3]);
    expect([...b64urlToBytes('AQI')]).toEqual([1, 2]); // padding is optional
    expect(bytesToB64url(new ArrayBuffer(0))).toBe('');
  });
});

describe('options from the server', () => {
  it('toCreateOptions turns the challenge, user id and excluded ids into bytes', () => {
    const o = toCreateOptions({
      rp: { id: 'cmx.cworks.com.eg', name: 'CMX' }, user: { id: 'AQID', name: 'a@b', displayName: 'A' }, challenge: 'BAUG',
      pubKeyCredParams: [{ type: 'public-key', alg: -7 }], excludeCredentials: [{ type: 'public-key', id: 'CAkK' }], authenticatorSelection: { residentKey: 'required', userVerification: 'required' },
    });
    expect([...new Uint8Array(o.challenge as ArrayBuffer)]).toEqual([4, 5, 6]);
    expect([...new Uint8Array(o.user.id as ArrayBuffer)]).toEqual([1, 2, 3]);
    expect([...new Uint8Array(o.excludeCredentials![0].id as ArrayBuffer)]).toEqual([8, 9, 10]);
    expect(o.rp.id).toBe('cmx.cworks.com.eg');
    expect(o.authenticatorSelection?.residentKey).toBe('required');
  });
  it('toCreateOptions accepts the JSON text too', () => {
    const o = toCreateOptions(JSON.stringify({ rp: { name: 'CMX' }, user: { id: 'AQID', name: 'a', displayName: 'A' }, challenge: 'BAUG', pubKeyCredParams: [] }));
    expect([...new Uint8Array(o.challenge as ArrayBuffer)]).toEqual([4, 5, 6]);
    expect(o.excludeCredentials).toBeUndefined();
  });
  it('toRequestOptions turns the challenge into bytes and keeps the rest; there is no allow list', () => {
    const o = toRequestOptions({ challenge: 'BAUG', rpId: 'cmx.cworks.com.eg', userVerification: 'required', timeout: 60000 });
    expect([...new Uint8Array(o.challenge as ArrayBuffer)]).toEqual([4, 5, 6]);
    expect(o.rpId).toBe('cmx.cworks.com.eg');
    expect(o.userVerification).toBe('required');
    expect(o.allowCredentials).toBeUndefined();
    const withList = toRequestOptions({ challenge: 'BAUG', allowCredentials: [{ type: 'public-key', id: 'AQID' }] });
    expect([...new Uint8Array(withList.allowCredentials![0].id as ArrayBuffer)]).toEqual([1, 2, 3]);
  });
});

describe('credentialToJson', () => {
  it('uses the browser\'s own toJSON when it has one', () => {
    const json = { id: 'x', type: 'public-key' };
    expect(credentialToJson({ toJSON: () => json } as unknown as PublicKeyCredential)).toBe(json);
  });
  it('writes a new passkey the way the server reads it when there is no toJSON', () => {
    const cred = {
      id: 'AQID', rawId: bytes(1, 2, 3).buffer, type: 'public-key', authenticatorAttachment: 'platform',
      response: { clientDataJSON: bytes(4, 5).buffer, attestationObject: bytes(6, 7).buffer, getTransports: () => ['internal'] },
      getClientExtensionResults: () => ({}),
    } as unknown as PublicKeyCredential;
    expect(credentialToJson(cred)).toEqual({
      id: 'AQID', rawId: 'AQID', type: 'public-key', authenticatorAttachment: 'platform', clientExtensionResults: {},
      response: { clientDataJSON: 'BAU', attestationObject: 'Bgc', transports: ['internal'] },
    });
  });
  it('writes a sign-in answer, with the user handle when there is one', () => {
    const base = {
      id: 'AQID', rawId: bytes(1, 2, 3).buffer, type: 'public-key',
      getClientExtensionResults: () => ({}),
    };
    const answer = (userHandle: ArrayBuffer | null) => ({ ...base, response: { clientDataJSON: bytes(4).buffer, authenticatorData: bytes(5).buffer, signature: bytes(6).buffer, userHandle } }) as unknown as PublicKeyCredential;
    expect(credentialToJson(answer(bytes(9).buffer))).toMatchObject({ response: { clientDataJSON: 'BA', authenticatorData: 'BQ', signature: 'Bg', userHandle: 'CQ' } });
    expect((credentialToJson(answer(null)) as { response: Record<string, unknown> }).response.userHandle).toBeUndefined();
  });
});
