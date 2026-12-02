import { afterEach, describe, expect, it, vi } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { ApiError, get } from '@/api/client';
import {
  clearNetworkRefused, isNetworkRefusal, isNetworkRefused, isPrivate, joinRanges, ltr, markNetworkRefused, needsClientNetworksTick, networksBody, parseRanges, privateParts, refusedSignOut, subscribeNetworkRefused,
} from './networks';

const lookup = (tree: unknown, key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);

afterEach(() => { vi.unstubAllGlobals(); clearNetworkRefused(); });

describe('allowed networks (0.30.0)', () => {
  it('parseRanges splits on commas and new lines and trims', () => {
    expect(parseRanges('203.0.113.0/24, 198.51.100.7\n  2001:db8::/48 ,\r\n\n')).toEqual(['203.0.113.0/24', '198.51.100.7', '2001:db8::/48']);
    expect(parseRanges('')).toEqual([]);
    expect(parseRanges(' , \n ,')).toEqual([]);
    expect(parseRanges('203.0.113.0/24,203.0.113.0/24')).toEqual(['203.0.113.0/24']);
    expect(joinRanges(['203.0.113.0/24', '198.51.100.7'])).toBe('203.0.113.0/24\n198.51.100.7');
  });

  it('isPrivate: private, loopback, link-local and unique-local ranges are not for allow-lists', () => {
    for (const r of ['10.0.0.0/8', '10.1.2.3', '172.16.0.0/12', '172.31.255.255', '192.168.1.0/24', '127.0.0.1', '169.254.0.0/16', '100.64.0.0/10', '::1', 'fe80::/10',
      'fd00::/8', 'fc00::/7', '::ffff:10.0.0.1', '0.0.0.0/0']) expect(isPrivate(r), r).toBe(true);
    for (const r of ['203.0.113.0/24', '198.51.100.7', '172.32.0.0/16', '2001:db8::/48', '8.8.8.0/24', '11.0.0.0/8']) expect(isPrivate(r), r).toBe(false);
    expect(privateParts(['203.0.113.0/24', '10.0.0.0/8', '192.168.0.1'])).toEqual(['10.0.0.0/8', '192.168.0.1']);
  });

  it('knows an answer the server refused for the network', () => {
    expect(isNetworkRefusal(403, new Headers({ 'X-Network-Refused': '1' }))).toBe(true);
    expect(isNetworkRefusal(403, new Headers())).toBe(false);
    expect(isNetworkRefusal(401, new Headers({ 'X-Network-Refused': '1' }))).toBe(false);
  });

  it('remembers a refusal for the whole page and tells who is listening', () => {
    const seen: boolean[] = [];
    const stop = subscribeNetworkRefused(() => seen.push(isNetworkRefused()));
    expect(isNetworkRefused()).toBe(false);
    markNetworkRefused();
    markNetworkRefused(); // once
    expect(isNetworkRefused()).toBe(true);
    stop();
    clearNetworkRefused();
    expect(seen).toEqual([true]);
  });

  it('the web client turns the header into the full-page message', async () => {
    vi.stubGlobal('fetch', async () => new Response(JSON.stringify({ title: 'x' }), { status: 403, headers: { 'X-Network-Refused': '1' } }));
    const e = await get('/assets').catch((x: unknown) => x);
    expect(e).toBeInstanceOf(ApiError);
    expect(isNetworkRefused()).toBe(true);
  });

  it('a plain 403 is not a network refusal', async () => {
    vi.stubGlobal('fetch', async () => new Response('{}', { status: 403 }));
    await get('/assets').catch(() => null);
    expect(isNetworkRefused()).toBe(false);
  });

  it('signs out of the technician view the technician way, and the full app the plain way', () => {
    expect(refusedSignOut('/tech')).toEqual({ wipePhone: true, to: '/login?next=%2Ftech%2F' });
    expect(refusedSignOut('/tech/jobs/5')).toEqual({ wipePhone: true, to: '/login?next=%2Ftech%2F' });
    expect(refusedSignOut('/technicians')).toEqual({ wipePhone: false, to: '/login' });
    expect(refusedSignOut('/assets')).toEqual({ wipePhone: false, to: '/login' });
  });

  it('has its words in both languages', () => {
    for (const tree of [en, ar]) {
      for (const k of ['title', 'intro', 'personNote', 'yourAddress', 'yourAddressUnknown', 'rangesLabel', 'rangesHint', 'coverApiKeys', 'coverApiKeysHint', 'save',
        'privateRange', 'lastChanged', 'refusedTitle', 'refusedBody', 'signOut', 'tryAgain']) expect(typeof lookup(tree, `networks.${k}`), k).toBe('string');
      expect(typeof lookup(tree, 'activity.actions.SignInRefusedNetwork')).toBe('string');
    }
  });
});

describe('your address in a sentence (E2)', () => {
  it('keeps an IPv6 address left to right inside Arabic text', () => {
    const shown = ltr('2001:db8::1');
    expect(shown).toBe('\u20662001:db8::1\u2069'); // left-to-right isolate … pop directional isolate
    const sentence = String(lookup(ar, 'networks.yourAddress')).replace('{{address}}', shown);
    expect(sentence).toContain('\u20662001:db8::1\u2069');
    expect(String(lookup(en, 'networks.yourAddress'))).toContain('{{address}}');
  });
});

describe('networks form in a CWorks support visit (0.30.1)', () => {
  it('asks for the tick only in a visit and only for a list that has entries', () => {
    expect(needsClientNetworksTick(true, ['203.0.113.0/24'])).toBe(true);
    expect(needsClientNetworksTick(true, [])).toBe(false);
    expect(needsClientNetworksTick(false, ['203.0.113.0/24'])).toBe(false);
  });
  it('sends confirmClientNetworks with the save', () => {
    expect(networksBody(['203.0.113.0/24'], true, true)).toEqual({ ranges: ['203.0.113.0/24'], coverApiKeys: true, confirmClientNetworks: true });
    expect(networksBody([], true, false)).toEqual({ ranges: [], coverApiKeys: false, confirmClientNetworks: false });
  });
});
