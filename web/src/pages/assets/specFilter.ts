/**
 * The asset list's rating filter (0.32.0), as the server reads repeated `spec` values:
 *   key:from..to   a range in the field's unit, either end open ("15..", "..22")
 *   key:=A|B       one of these choices
 *   key:~text      contains
 * The server refuses a term it can't read with a 400, so nothing here writes one: empty rows and invalid terms are left out. Pure.
 */
export type SpecFilterTerm =
  | { key: string; kind: 'range'; from: string; to: string }
  | { key: string; kind: 'choice'; values: string[] }
  | { key: string; kind: 'contains'; text: string };

/** Ratings a person can filter on at once. */
export const SPEC_MAX_ROWS = 4;

const NUMBER = /^-?\d+(?:\.\d+)?$/;
const KEY = /^[^:\s]+$/;

/** True when a typed number is one the server reads: "15", "7.5", "-20". */
export const isSpecNumber = (s: string) => NUMBER.test(s.trim());

/** True when the two ends are numbers (or empty) and `from` is not above `to`; used by the form to refuse a backwards range. */
export function rangeOk(from: string, to: string): boolean {
  const f = from.trim(), t = to.trim();
  if ((f && !isSpecNumber(f)) || (t && !isSpecNumber(t))) return false;
  return !(f && t && Number(f) > Number(t));
}

/** A select option the `=A|B` form can carry: one with a bar can't be told apart from two choices. */
export const choiceUsable = (option: string) => !option.includes('|') && option.trim() !== '';

function termText(term: SpecFilterTerm): string | null {
  const key = term.key.trim();
  if (!KEY.test(key)) return null;
  switch (term.kind) {
    case 'range': {
      const from = term.from.trim(), to = term.to.trim();
      if (!from && !to) return null;
      return rangeOk(from, to) ? `${key}:${from}..${to}` : null;
    }
    case 'choice': {
      const values = term.values.map((v) => v.trim()).filter(choiceUsable);
      return values.length ? `${key}:=${values.join('|')}` : null;
    }
    case 'contains': {
      const text = term.text.trim();
      return text ? `${key}:~${text}` : null;
    }
  }
}

/** The `spec` values for the rows: one per row that has something to ask and could be read; the rest are dropped. */
export function specParams(terms: SpecFilterTerm[]): string[] {
  return terms.map(termText).filter((s): s is string => s !== null);
}

/** Reads one `spec` value back into a row (to reopen a saved view or a shared address); null when it isn't a term the server accepts. */
export function parseSpecParam(raw: string): SpecFilterTerm | null {
  const i = raw.indexOf(':');
  if (i <= 0) return null;
  const key = raw.slice(0, i), rest = raw.slice(i + 1);
  let term: SpecFilterTerm | null = null;
  if (rest.startsWith('=')) term = { key, kind: 'choice', values: rest.slice(1).split('|') };
  else if (rest.startsWith('~')) term = { key, kind: 'contains', text: rest.slice(1) };
  else {
    const m = /^(-?\d+(?:\.\d+)?)?\.\.(-?\d+(?:\.\d+)?)?$/.exec(rest);
    if (m) term = { key, kind: 'range', from: m[1] ?? '', to: m[2] ?? '' };
  }
  return term && termText(term) !== null ? term : null;
}

/** The `spec` values of an address that the server will accept; anything else (a hand-typed address) is left out. */
export const cleanSpecParams = (values: string[]): string[] => values.filter((v) => parseSpecParam(v) !== null);

/**
 * The filter rows an address shows: its terms that can be read and, once the category's rating fields are known (`keys`), only those
 * whose field applies to it. `keys` null means the fields haven't loaded yet, so nothing is dropped. Applying a saved view or going
 * back changes the category and the terms together; this is the one place that decides what rows result.
 */
export function rowsFromAddress(values: string[], keys: string[] | null): SpecFilterTerm[] {
  return values.map(parseSpecParam).filter((t): t is SpecFilterTerm => t !== null && (keys === null || keys.includes(t.key)));
}
