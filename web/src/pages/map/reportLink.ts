/**
 * 0.42.0 (§5): where "New work order" goes from a report on the map: the new work order form with the place picked near the tapped spot and
 * the spot itself (6 decimals, about 10 cm). Empty values are left out, so the form starts as it would without them.
 */
export type ReportPlace = { siteId: string | null; locationId?: string | null; assetId?: string | null; lat: number; lng: number };

const six = (v: number) => String(Number(v.toFixed(6)));

/** `kind` is the form to open: only the work order's is a page (a request opens in a dialog on the map). */
export function reportLink(_kind: 'workOrder', place: ReportPlace): string {
  const q = new URLSearchParams();
  if (place.siteId) q.set('siteId', place.siteId);
  if (place.locationId) q.set('locationId', place.locationId);
  if (place.assetId) q.set('assetId', place.assetId);
  q.set('lat', six(place.lat));
  q.set('lng', six(place.lng));
  return `/work-orders/new?${q.toString()}`;
}
