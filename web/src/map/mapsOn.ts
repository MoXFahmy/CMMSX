import type { Me } from '@/api/types';

/** 0.42.0 (D4): maps show when the server has a map style and the organization's switch is on; otherwise nothing of maps is shown. */
export function mapsOn(me?: Me | null): boolean {
  return !!me?.maps?.styleUrl && !!me.tenant.settings.maps?.on;
}
