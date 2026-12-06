import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import en from './en.json';
import ar from './ar.json';

type Tree = { [k: string]: string | Tree };
const PLURAL = /_(zero|one|two|few|many|other)$/;

/** key path → text, with plural forms grouped under their base key. */
function flatten(t: Tree, prefix = ''): Map<string, string[]> {
  const out = new Map<string, string[]>();
  for (const [k, v] of Object.entries(t)) {
    if (typeof v !== 'string') { for (const [kk, vv] of flatten(v, `${prefix}${k}.`)) out.set(kk, vv); continue; }
    const key = prefix + k.replace(PLURAL, '');
    out.set(key, [...(out.get(key) ?? []), v]);
  }
  return out;
}
const names = (texts: string[]) => new Set(texts.flatMap((s) => [...s.matchAll(/\{\{(\w+)\}\}/g)].map((m) => m[1])));

describe('Arabic wording', () => {
  const english = flatten(en as Tree);
  const arabic = flatten(ar as Tree);

  it('has every English phrase', () => {
    expect([...english.keys()].filter((k) => !arabic.has(k))).toEqual([]);
  });

  it('keeps the values each phrase shows (names, numbers, dates)', () => {
    const wrong = [...english].filter(([k, texts]) => {
      const want = names(texts); want.delete('count'); // Arabic plural forms may spell out one and two
      const got = names(arabic.get(k) ?? []); got.delete('count');
      return [...want].some((n) => !got.has(n)) || [...got].some((n) => !want.has(n));
    }).map(([k]) => k);
    expect(wrong).toEqual([]);
  });
});

// Final review F5: a map, phone or area-give text that puts a count before a noun has its plural forms in both languages (English one and
// other; Arabic zero, one, two, few, many and other, CLDR), so "Gave 1 jobs" can't come back. Units (m, km) don't take a plural.
describe('counted map and phone texts', () => {
  const COUNTED = /\{\{(n|count)\}\} (?!m\b|km\b|of\b|not\b)[A-Za-z]{2,}/;
  const forms = (t: Tree, path: string) => {
    const node = path.split('.').slice(0, -1).reduce<Tree>((d, k) => d[k] as Tree, t);
    const base = path.split('.').at(-1)!;
    return Object.keys(node).filter((k) => k.replace(PLURAL, '') === base && k !== base).map((k) => k.slice(base.length + 1)).sort();
  };
  const counted = [...flatten(en as Tree)].filter(([k, texts]) => /^(map|techMap|phones)\./.test(k) && texts.some((x) => COUNTED.test(x))).map(([k]) => k);

  it('finds the counted texts', () => {
    expect(counted).toEqual(expect.arrayContaining(['map.inArea', 'map.gave', 'map.squareCount', 'phones.notSyncedDays']));
  });
  it('gives each of them every plural form', () => {
    expect(counted.map((k) => [k, forms(en as Tree, k)])).toEqual(counted.map((k) => [k, ['one', 'other']]));
    const arabic = ['few', 'many', 'one', 'other', 'two'];
    expect(counted.map((k) => [k, forms(ar as Tree, k).filter((f) => f !== 'zero')])).toEqual(counted.map((k) => [k, arabic]));
  });
});

describe('cause labels (0.14.0)', () => {
  it('keeps the cause notes apart from the cause code, in both languages', () => {
    for (const l of [en, ar] as Record<string, Record<string, unknown>>[]) {
      const wo = l.wo as Record<string, string>, codes = l.codes as Record<string, string>, tech = l.tech as Record<string, string>;
      expect(wo.causeNotes).not.toBe(codes.cause);
      expect(tech.cause).not.toBe(tech.failureCode);
    }
  });
});

/**
 * Every "<path>.<key>" that appears twice inside one object of a JSON text. JSON.parse keeps only the last copy, so a repeat silently
 * drops the first block (0.30.0 lost the bell's words this way). The same key in two sibling objects is fine: each object has its own set.
 */
function repeatedKeys(text: string): string[] {
  const repeats: string[] = [];
  const seen: (Set<string> | null)[] = []; // one set per open object, null for an array
  const path: string[] = [];               // the keys of the open objects, for the message
  let i = 0;
  let lastKey = '';
  const skipSpace = () => { while (i < text.length && /\s/.test(text[i])) i++; };
  while (i < text.length) {
    const c = text[i];
    if (c === '"') {
      let s = '';
      i++;
      while (i < text.length && text[i] !== '"') {
        if (text[i] === '\\') { s += text[i] + text[i + 1]; i += 2; } else { s += text[i]; i++; }
      }
      i++; // closing quote
      const at = i;
      skipSpace();
      const set = seen[seen.length - 1];
      if (text[i] === ':' && set) {
        if (set.has(s)) repeats.push([...path.filter(Boolean), s].join('.'));
        else set.add(s);
        lastKey = s;
      }
      i = text[i] === ':' ? i : at;
      continue;
    }
    if (c === '{') { seen.push(new Set()); path.push(lastKey); lastKey = ''; }
    else if (c === '[') { seen.push(null); path.push(lastKey); lastKey = ''; }
    else if (c === '}' || c === ']') { seen.pop(); path.pop(); }
    i++;
  }
  return repeats;
}

describe('locale files', () => {
  it('repeat no key within an object', () => {
    for (const f of ['en.json', 'ar.json']) {
      expect({ f, repeats: repeatedKeys(readFileSync(new URL(`./${f}`, import.meta.url), 'utf8')) }).toEqual({ f, repeats: [] });
    }
  });

  it('finds a repeat, not a sibling, and reads escaped quotes', () => {
    expect(repeatedKeys('{"a":{"x":"1","x":"2"},"b":{"x":"3"}}')).toEqual(['a.x']);
    expect(repeatedKeys('{"a":{"x":"say \\"y\\": 1"},"b":{"x":"3"}}')).toEqual([]);
    expect(repeatedKeys('{"a":"1","a":"2"}')).toEqual(['a']);
    expect(repeatedKeys('{"l":[{"x":1},{"x":2}]}')).toEqual([]);
  });

  it('give the bell and the sign-in alerts page their own words', () => {
    const e = en as unknown as Record<string, Record<string, string>>;
    const a = ar as unknown as Record<string, Record<string, string>>;
    expect(e.alerts.title).toBe('Needs attention');
    expect(e.signInAlerts.title).toBe('Sign-in alerts');
    expect(e.alerts.overdue_one).toBeDefined();
    expect(a.alerts.overdue_one).toBeDefined();
    expect(a.signInAlerts.intro).toBeDefined();
  });
});
