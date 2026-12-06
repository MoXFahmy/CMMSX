/**
 * 0.42.0 (§7): where the defects of a linear asset sit on the "Along the line" strip, pure. A point is at its share of the range and has no
 * width; a stretch is clamped to the range; anything wholly outside the range (it was narrowed after the work was entered) is left out (D7).
 * The strip runs start to end, left to right, in both languages (C16), so `dir` changes nothing here: the page keeps the bar `dir="ltr"`.
 */
export type StripItem = { fromKm: number; toKm: number | null; closed: boolean };
export type StripBar<T extends StripItem> = { item: T; leftPct: number; widthPct: number | null; closed: boolean };

const pct = (v: number) => Math.round(v * 100) / 100;

export function stripLayout<T extends StripItem>(startKm: number, endKm: number, items: T[], _dir?: 'ltr' | 'rtl'): StripBar<T>[] {
  const span = endKm - startKm;
  if (!(span > 0)) return [];
  const at = (km: number) => ((km - startKm) / span) * 100;
  const bars: StripBar<T>[] = [];
  for (const item of items) {
    const { fromKm, toKm, closed } = item;
    if (toKm == null || toKm <= fromKm) {
      if (fromKm < startKm || fromKm > endKm) continue;
      bars.push({ item, leftPct: pct(at(fromKm)), widthPct: null, closed });
      continue;
    }
    if (toKm < startKm || fromKm > endKm) continue;
    const from = Math.max(fromKm, startKm);
    const to = Math.min(toKm, endKm);
    bars.push({ item, leftPct: pct(at(from)), widthPct: pct(at(to) - at(from)), closed });
  }
  return bars;
}
