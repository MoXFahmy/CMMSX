import { useEffect } from 'react';
import { useAuthOptional } from '@/auth/AuthContext';
import { resolveZone } from './tools';

/** The last organization zone this phone saw, kept so tool times read right when the phone is offline and the sign-in details are not at hand. */
export const ZONE_KEY = 'cmms.tech.zone';

const remembered = (): string | null => { try { return localStorage.getItem(ZONE_KEY); } catch { return null; } };

/**
 * The organization's time zone for tool times (0.41.0): the signed-in organization's when known (and remembered), else the last one this phone saw, else the
 * phone's own. The bundle carries no zone, so a phone that has never been online with the full app uses its own until it sees one.
 */
export function useOrgZone(): string {
  const known = useAuthOptional()?.me?.tenant.settings.timeZone || undefined;
  useEffect(() => { if (known) try { localStorage.setItem(ZONE_KEY, known); } catch { /* storage full or blocked: the zone is just not remembered */ } }, [known]);
  return resolveZone(known, remembered(), Intl.DateTimeFormat().resolvedOptions().timeZone);
}
