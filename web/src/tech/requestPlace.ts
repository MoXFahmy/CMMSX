/**
 * The place a phone request is sent with. A scanned LOCATION sends its location; a scanned ASSET sends the asset
 * and no location, so a request made offline still saves when the asset was moved since the phone's last refresh:
 * the server takes the location from the asset itself (WorkRequestEndpoints).
 */
export function requestPlace(p: { kind: string; siteId: string; assetId: string | null; locationId: string | null }): { siteId: string; assetId: string | null; locationId: string | null } {
  if (p.kind === 'location') return { siteId: p.siteId, assetId: null, locationId: p.locationId };
  return { siteId: p.siteId, assetId: p.assetId, locationId: null };
}
