import type { AssetOption } from '../AssetPicker';
import type { PlaceAsset, PlaceValue } from './placeChange';

/** Pages joined into one list without repeats: an asset can shift across an offset boundary between loads, and the picker rejects duplicates. `initial` goes first, and a page's copy of the same asset is dropped. */
export function flattenAssets(pages: AssetOption[][], initial?: AssetOption | null): AssetOption[] {
  const seen = new Set<string>();
  const out: AssetOption[] = [];
  for (const o of [...(initial ? [initial] : []), ...pages.flat()]) {
    if (seen.has(o.id)) continue;
    seen.add(o.id);
    out.push(o);
  }
  return out;
}

/**
 * The asset the place rules judge (placeChange keeps one it cannot judge), present whenever an asset is chosen.
 * An asset that doesn't know its own place gets the value's place once, remembered in `captured` by asset id,
 * so moving the location up and back never reads as "not at this place".
 */
export function rememberedAsset(value: PlaceValue, picked: AssetOption | null, initial: AssetOption | null | undefined, captured: Map<string, PlaceAsset>): PlaceAsset | null {
  const id = value.assetId;
  if (!id) return null;
  const sources = [picked, initial].filter((o): o is AssetOption => !!o && o.id === id);
  // A source that knows its place wins over anything captured earlier from the value.
  const knows = sources.find((o) => o.siteId !== undefined && o.locationId !== undefined);
  if (knows) return { id, siteId: knows.siteId!, locationId: knows.locationId! };
  const src = sources[0] ?? null;
  let known = captured.get(id);
  if (!known) {
    known = { id, siteId: src?.siteId ?? value.siteId ?? '', locationId: src?.locationId !== undefined ? src.locationId : value.locationId };
    captured.set(id, known);
  }
  return known;
}
