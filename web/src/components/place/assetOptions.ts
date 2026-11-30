import type { AssetOption } from '../AssetPicker';
import type { PlaceAsset, PlaceValue } from './placeChange';

/** Pages joined into one list without repeats: an asset can shift across an offset boundary between loads, and the picker rejects duplicates. `initial` goes first when no page has it. */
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
  const src = picked?.id === id ? picked : initial?.id === id ? initial : null;
  if (src && src.siteId !== undefined && src.locationId !== undefined) return { id, siteId: src.siteId, locationId: src.locationId };
  let known = captured.get(id);
  if (!known) {
    known = { id, siteId: src?.siteId ?? value.siteId ?? '', locationId: src?.locationId !== undefined ? src.locationId : value.locationId };
    captured.set(id, known);
  }
  return known;
}
