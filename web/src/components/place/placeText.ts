export type PlaceParts = { siteName?: string | null; locationPath?: string | null; assetNumber?: string | null; assetName?: string | null };

/** One line for where a record is: "AC-1 · Chiller · Site › B1 › R1". The asset leads when there is one; the site is shown when asked, or when there is no location to show instead. */
export function placeText(p: PlaceParts, opts: { withSite: boolean }): string {
  const asset = [p.assetNumber, p.assetName].filter(Boolean).join(' · ');
  const place = opts.withSite
    ? [p.siteName, p.locationPath].filter(Boolean).join(' › ')
    : (p.locationPath || p.siteName || '');
  return [asset, place].filter(Boolean).join(' · ');
}
