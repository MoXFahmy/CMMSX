import type { CustomField } from '@/api/types';
import { aiOn, type AiStatus } from '@/components/aiStatus';
import { pick } from '@/components/bilingual';
import type { PrintedField } from '@/print/JobCardBody';

/**
 * Specification ratings on screen and on paper (0.32.0). A rating is one value ("15"), a pair or triple ("400/690") or a range
 * ("380..415", typed "380-415" or "380 to 415"), read as the server's `Rating` reads it. Pure.
 */
type ParsedRating = { shape: 'single' | 'list' | 'range'; texts: string[]; values: number[] };

const NUMBER = String.raw`-?[0-9]+(?:\.[0-9]+)?`;
const SINGLE = new RegExp(`^${NUMBER}$`);
const RANGE = new RegExp(String.raw`^(${NUMBER})\s*(?:-|–|\.\.|\s+to\s+)\s*(${NUMBER})$`);
const LIST = new RegExp(String.raw`^${NUMBER}(?:\s*/\s*${NUMBER}){1,2}$`);

/** A number as the server stores it: no leading or trailing zeros, no "-0". */
function tidy(n: string): string {
  const negative = n.startsWith('-');
  const [whole, fraction = ''] = (negative ? n.slice(1) : n).split('.');
  const int = whole.replace(/^0+(?=\d)/, '');
  const frac = fraction.replace(/0+$/, '');
  const out = frac ? `${int}.${frac}` : int;
  return negative && out !== '0' ? `-${out}` : out;
}

function parseRating(text?: string | null): ParsedRating | null {
  const s = (text ?? '').trim().replace(/−/g, '-');
  if (!s) return null;
  if (SINGLE.test(s)) return { shape: 'single', texts: [tidy(s)], values: [Number(s)] };
  const range = RANGE.exec(s);
  if (range) {
    const ends = [range[1], range[2]].sort((a, b) => Number(a) - Number(b));
    if (Number(ends[0]) === Number(ends[1])) return { shape: 'single', texts: [tidy(ends[0])], values: [Number(ends[0])] };
    return { shape: 'range', texts: ends.map(tidy), values: ends.map(Number) };
  }
  if (LIST.test(s)) {
    const parts = s.split('/').map((p) => p.trim());
    return { shape: 'list', texts: parts.map(tidy), values: parts.map(Number) };
  }
  return null;
}

/** "14.9 kW", "400/690 V", "380–415 V"; the bare value without a unit. Text that isn't a rating is shown as it is, without the unit. */
export function formatRating(value?: string | null, unit?: string | null): string {
  const r = parseRating(value);
  if (!r) return (value ?? '').trim();
  const text = r.shape === 'range' ? `${r.texts[0]}–${r.texts[1]}` : r.texts.join('/');
  const u = unit?.trim();
  return u ? `${text} ${u}` : text;
}

/** True when any value of a pair, or either end of a range, is below `min` or above `max`. A missing limit is open. */
export function isOutside(value?: string | null, min?: number | null, max?: number | null): boolean {
  const r = parseRating(value);
  return !!r && r.values.some((v) => (min != null && v < min) || (max != null && v > max));
}

/** The usual range as words for the mark: "0.37–315 kW", "≤ 500 V", "≥ 10"; null when there is none. */
export function rangeText(min?: number | null, max?: number | null, unit?: string | null): string | null {
  if (min == null && max == null) return null;
  const text = min != null && max != null ? `${min}–${max}` : min != null ? `≥ ${min}` : `≤ ${max}`;
  const u = unit?.trim();
  return u ? `${text} ${u}` : text;
}

/** A custom field that holds a rating: a specification of type Number. */
export const isRating = (f: CustomField) => !!f.isSpecification && f.dataType === 'Number';

/** A custom field's value for a page or a print: ratings with their unit, everything else as stored; null when empty. */
export function shownValue(f: CustomField, v?: string | null): string | null {
  if (v == null || v.trim() === '') return null;
  return isRating(f) ? formatRating(v, f.unit) : v;
}

/** The asset's custom fields as the job card prints them (the label in the print's language when it has one). */
export function printedAssetFields(defs: CustomField[], values?: Record<string, string | null> | null, lang?: string): PrintedField[] {
  return defs.map((d) => ({ key: d.key, label: pick(d.label, d.labelAr, lang), value: shownValue(d, values?.[d.key]) }));
}

/**
 * The Read nameplate button: hidden from people who can't record nameplates, and while AI is off or readings are set to 0;
 * disabled ("used up") once the month's readings are used.
 */
export function readButton(status: AiStatus | null | undefined, canRecord: boolean): 'hidden' | 'usedUp' | 'ready' {
  if (!canRecord || !status || !aiOn(status) || !status.readings || status.readings.limit === 0) return 'hidden';
  return status.readings.limit > 0 && status.readings.used >= status.readings.limit ? 'usedUp' : 'ready';
}
