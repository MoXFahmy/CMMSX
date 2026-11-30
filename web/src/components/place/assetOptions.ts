import type { AssetOption } from '../AssetPicker';
import type { PlaceAsset, PlaceMode, PlaceValue } from './placeChange';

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
export function rememberedAsset(value: PlaceValue, picked: AssetOption | null, initial: AssetOption | null | undefined, captured: Map<string, PlaceAsset>, mode: PlaceMode = 'form'): PlaceAsset | null {
  const id = value.assetId;
  if (!id) return null;
  const sources = [picked, initial].filter((o): o is AssetOption => !!o && o.id === id);
  // A source that knows its place wins over anything captured earlier from the value.
  const knows = sources.find((o) => o.siteId !== undefined && o.locationId !== undefined);
  if (knows) return { id, siteId: knows.siteId!, locationId: knows.locationId! };
  // A filter opened from a link may not know the asset's place yet: judge nothing (and capture nothing) until it does.
  if (mode === 'filter') return null;
  const src = sources[0] ?? null;
  let known = captured.get(id);
  if (!known) {
    known = { id, siteId: src?.siteId ?? value.siteId ?? '', locationId: src?.locationId !== undefined ? src.locationId : value.locationId };
    captured.set(id, known);
  }
  return known;
}

/** The site box: a form always has a site (it can be changed, not emptied); a filter may be emptied. */
export function siteBoxBehaviour(mode: PlaceMode): { clearable: boolean; allowDeselect: boolean } {
  const filter = mode === 'filter';
  return { clearable: filter, allowDeselect: filter };
}

/** The second line of an asset option. Without a chosen site (`withSite`) it leads with the asset's site; a search hit leads with its parent. */
export function assetSubLine(o: AssetOption, opts: { searching: boolean; withSite: boolean }, inParent: (n: string) => string): string | null {
  const place = (opts.withSite && o.siteName ? [o.siteName, o.locationPath] : [o.locationPath]).filter(Boolean).join(' › ') || null;
  if (opts.searching && o.parentNumber) return [inParent(o.parentNumber), place].filter(Boolean).join(' · ');
  return place;
}
