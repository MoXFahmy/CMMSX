import type { HierarchyLocation } from '@/api/types';

/** 0.29.5: every rule that links site, location and asset in a picker lives here, as pure functions. */
export type PlaceValue = { siteId: string | null; locationId: string | null; assetId: string | null };
export type PlaceAsset = { id: string; siteId: string; locationId: string | null };
export type PlaceMode = 'form' | 'filter';
export type AssetScope = 'location' | 'site';
export type PlaceEdit =
  | { kind: 'site'; siteId: string | null }
  | { kind: 'location'; locationId: string | null }
  | { kind: 'asset'; asset: PlaceAsset | null };
/** `cleared` lists what a site or location edit emptied, so the form can say so. An asset edit fills or replaces and reports none. */
export type PlaceResult = { value: PlaceValue; cleared: ('location' | 'asset')[] };

/** True when `locationId` is `underId` or sits anywhere below it. The walk stops after `locations.length` steps, so a cycle ends. */
export function isAtOrBelow(locations: HierarchyLocation[], locationId: string | null, underId: string): boolean {
  const byId = new Map(locations.map((l) => [l.id, l]));
  let current = locationId;
  for (let steps = 0; current && steps <= locations.length; steps++) {
    if (current === underId) return true;
    current = byId.get(current)?.parentId ?? null;
  }
  return false;
}

/** The site to start a form with: the only one a person sees, and only while the site is still empty. */
export function initialSite(sites: { id: string }[], value: PlaceValue): string | null {
  return sites.length === 1 && value.siteId === null ? sites[0].id : null;
}

export function placeChange(
  value: PlaceValue,
  edit: PlaceEdit,
  ctx: { locations: HierarchyLocation[]; asset: PlaceAsset | null; mode: PlaceMode; assetScope: AssetScope },
): PlaceResult {
  const { locations, asset, mode, assetScope } = ctx;
  const byId = new Map(locations.map((l) => [l.id, l]));

  if (edit.kind === 'site') {
    const siteId = edit.siteId;
    const dropLocation = value.locationId !== null && (siteId === null || byId.get(value.locationId)?.siteId !== siteId);
    const dropAsset = value.assetId !== null && (siteId === null || (asset !== null && asset.siteId !== siteId));
    return {
      value: { siteId, locationId: dropLocation ? null : value.locationId, assetId: dropAsset ? null : value.assetId },
      cleared: [...(dropLocation ? (['location'] as const) : []), ...(dropAsset ? (['asset'] as const) : [])],
    };
  }

  if (edit.kind === 'location') {
    const locationId = edit.locationId;
    if (locationId === null) return { value: { ...value, locationId: null }, cleared: [] };
    const siteId = byId.get(locationId)?.siteId ?? value.siteId;
    const dropAsset = value.assetId !== null && asset !== null
      && !(assetScope === 'location' ? isAtOrBelow(locations, asset.locationId, locationId) : asset.siteId === siteId);
    return { value: { siteId, locationId, assetId: dropAsset ? null : value.assetId }, cleared: dropAsset ? ['asset'] : [] };
  }

  const picked = edit.asset;
  if (picked === null) return { value: { ...value, assetId: null }, cleared: [] };
  let locationId: string | null;
  if (assetScope === 'site') {
    // Parent box: a chosen location of the same site stays; otherwise the asset's own place fills it.
    const keeps = value.locationId !== null && byId.get(value.locationId)?.siteId === picked.siteId;
    locationId = keeps ? value.locationId : picked.locationId;
  } else if (mode === 'filter') {
    // Never narrow to the asset's own place: its history from before a move still lists.
    locationId = value.locationId !== null && isAtOrBelow(locations, picked.locationId, value.locationId) ? value.locationId : null;
  } else {
    locationId = picked.locationId;
  }
  return { value: { siteId: picked.siteId, locationId, assetId: picked.id }, cleared: [] };
}
