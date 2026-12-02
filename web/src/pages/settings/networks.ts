/**
 * Allowed networks (0.30.0, design §6.5): helpers for Settings › Security › Allowed networks and for the full-page message a refused request
 * shows. Pure and without the DOM, so they are tested on their own. The server has the last word on every rule (it reads the ranges again);
 * these only save a round trip and explain.
 */

/** The header the server adds to a 403 that is about the network (the session stays; coming back inside carries on). */
export const NETWORK_REFUSED_HEADER = 'X-Network-Refused';

/** The ranges typed or pasted: split on commas and new lines, trimmed, without empty parts or repeats, in the order given. */
export function parseRanges(text: string): string[] {
  const parts = text.split(/[,\n\r;]/).map((p) => p.trim()).filter(Boolean);
  return parts.filter((p, i) => parts.indexOf(p) === i);
}

/** The ranges as the text box shows them: one on each line. */
export const joinRanges = (ranges: readonly string[]) => ranges.join('\n');

/**
 * An address inside a sentence, kept left to right (Unicode isolates): in Arabic an IPv6 address's colons and digits would otherwise be
 * reordered by the right-to-left text around it.
 */
export const ltr = (text: string) => `\u2066${text}\u2069`;

type Parsed = { v6: boolean; value: bigint };

function parseV4(text: string): bigint | null {
  const m = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(text);
  if (!m) return null;
  const octets = m.slice(1).map(Number);
  if (octets.some((o) => o > 255)) return null;
  return octets.reduce((n, o) => (n << 8n) | BigInt(o), 0n);
}

function parseV6(raw: string): bigint | null {
  let text = raw.split('%')[0]; // a zone id isn't part of the address
  const tail = /(\d{1,3}(?:\.\d{1,3}){3})$/.exec(text); // ::ffff:10.0.0.1
  if (tail) {
    const v4 = parseV4(tail[1]);
    if (v4 === null) return null;
    text = text.slice(0, text.length - tail[1].length) + `${(v4 >> 16n).toString(16)}:${(v4 & 0xffffn).toString(16)}`;
  }
  const halves = text.split('::');
  if (halves.length > 2) return null;
  const side = (s: string) => (s === '' ? [] : s.split(':'));
  const head = side(halves[0]);
  const rest = halves.length === 2 ? side(halves[1]) : [];
  const missing = 8 - head.length - rest.length;
  if (halves.length === 2 ? missing < 1 : missing !== 0) return null;
  const groups = [...head, ...Array<string>(halves.length === 2 ? missing : 0).fill('0'), ...rest];
  if (groups.length !== 8 || groups.some((g) => !/^[0-9a-fA-F]{1,4}$/.test(g))) return null;
  return groups.reduce((n, g) => (n << 16n) | BigInt(`0x${g}`), 0n);
}

/** An address; an IPv4 address written as IPv6 (::ffff:a.b.c.d) is the IPv4 one. */
function parseAddress(text: string): Parsed | null {
  const v4 = parseV4(text);
  if (v4 !== null) return { v6: false, value: v4 };
  const v6 = text.includes(':') ? parseV6(text) : null;
  if (v6 === null) return null;
  return v6 >> 32n === 0xffffn ? { v6: false, value: v6 & 0xffffffffn } : { v6: true, value: v6 };
}

/** The first and last address of a range ("203.0.113.0/24"; a bare address is that one address), or null when it isn't one. */
function span(range: string): { v6: boolean; first: bigint; last: bigint } | null {
  const [address, prefixText, extra] = range.trim().split('/');
  if (extra !== undefined) return null;
  const parsed = parseAddress(address);
  if (!parsed) return null;
  const mapped = !parsed.v6 && address.includes(':'); // ::ffff:a.b.c.d/N counts the prefix from the IPv6 start
  const bits = parsed.v6 ? 128 : 32;
  let prefix = bits;
  if (prefixText !== undefined) {
    if (!/^\d{1,3}$/.test(prefixText)) return null;
    prefix = Number(prefixText) - (mapped ? 96 : 0);
    if (prefix < 0 || prefix > bits) return null;
  }
  const hostMask = (1n << BigInt(bits - prefix)) - 1n;
  const first = parsed.value & ~hostMask;
  return { v6: parsed.v6, first, last: first | hostMask };
}

/** Not for an allow-list: private, loopback, link-local, unique-local and shared (carrier-grade NAT) space. */
const NOT_PUBLIC = ['0.0.0.0/8', '10.0.0.0/8', '100.64.0.0/10', '127.0.0.0/8', '169.254.0.0/16', '172.16.0.0/12', '192.168.0.0/16', '::/128', '::1/128', 'fe80::/10', 'fc00::/7']
  .map((r) => span(r)!);

/** Whether a range is, holds or overlaps non-public space (so "0.0.0.0/0" isn't a list either). A part that isn't a range is not "private" (the server names it). */
export function isPrivate(range: string): boolean {
  const s = span(range);
  return !!s && NOT_PUBLIC.some((p) => p.v6 === s.v6 && p.first <= s.last && s.first <= p.last);
}

/** The parts of the list that can't be saved because they are non-public, in order. */
export const privateParts = (ranges: readonly string[]) => ranges.filter(isPrivate);

/** Whether an answer is the server refusing a signed-in person for their network (not for permissions: a plain 403 has no header). */
export const isNetworkRefusal = (status: number, headers: Headers) => status === 403 && headers.get(NETWORK_REFUSED_HEADER) === '1';

// ---------------- The full-page message ----------------

/**
 * Once the server refuses a request for the network, the whole page says so (with a sign-out button) rather than every screen failing on its
 * own. A tiny store the page listens to (`useSyncExternalStore`); the session isn't ended, so a reload from inside the network carries on.
 */
let refused = false;
const listeners = new Set<() => void>();

export const isNetworkRefused = () => refused;

export function markNetworkRefused() {
  if (refused) return;
  refused = true;
  listeners.forEach((l) => l());
}

export function clearNetworkRefused() {
  if (!refused) return;
  refused = false;
  listeners.forEach((l) => l());
}

export function subscribeNetworkRefused(listener: () => void) {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

/**
 * Where "Sign out" on the full-page message goes. In the technician view (and so the Android app, which opens there) it signs out the way the
 * technician view does: the phone's copy of the person's jobs is wiped and the sign-in page comes back to /tech. In the full web app it just
 * goes to the sign-in page.
 */
export function refusedSignOut(pathname: string): { wipePhone: boolean; to: string } {
  const tech = pathname === '/tech' || pathname.startsWith('/tech/');
  return tech ? { wipePhone: true, to: '/login?next=%2Ftech%2F' } : { wipePhone: false, to: '/login' };
}

/** In a CWorks support visit (0.30.1) a list with entries must be ticked as checked against the client's office networks: CWorks could otherwise lock their office out. */
export const needsClientNetworksTick = (inVisit: boolean, ranges: readonly string[]) => inVisit && ranges.length > 0;

/** What the allowed-networks save sends: `confirmClientNetworks` always rides along (the server asks for it only in a visit). */
export const networksBody = (ranges: string[], cover: boolean, confirmed: boolean) => ({ ranges, coverApiKeys: ranges.length > 0 && cover, confirmClientNetworks: confirmed });
