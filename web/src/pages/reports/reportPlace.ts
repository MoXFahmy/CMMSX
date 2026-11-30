import type { PlaceValue } from '@/components/place/placeChange';

/** A report's site only counts when the report shows a site box; otherwise it's never read or written (0.29.5). */
export function reportPlaceValue(siteShown: boolean, siteId: string | null, assetId: string | null): PlaceValue {
  return { siteId: siteShown ? siteId : null, locationId: null, assetId };
}
export function reportPlacePatch(siteShown: boolean, v: PlaceValue): Record<string, string | null> {
  return siteShown ? { siteId: v.siteId, assetId: v.assetId } : { assetId: v.assetId };
}
