import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { fromNow } from '@/components/utils';

export type LastChanged = { key: string; userName: string | null; timestamp: string };

/** The key every settings page shares for what it asks, so one call can drop them all after a save. */
export const LAST_CHANGED = 'last-changed';

/** The newest of the rows (a page's settings together), or undefined when none was ever changed. */
export function newest(rows: LastChanged[] | undefined): LastChanged | undefined {
  return rows?.reduce<LastChanged | undefined>((a, r) => (!a || r.timestamp > a.timestamp ? r : a), undefined);
}

/**
 * "Last changed by Admin, 3 days ago" for a settings page (0.30.0, 0.25.0-4), from the activity log. `keys` are the log's setting keys
 * ("settings.timeZone"); one ending in ".*" means any setting of that kind ("settings.*": the page as a whole). A site's own settings
 * ("site.*") are asked for with the site's id. Undefined until something was changed, or when the person may not read the log.
 */
export function useLastChanged(entityType: 'Tenant' | 'Site', keys: string[], opts: { entityId?: string; enabled?: boolean } = {}) {
  const { t } = useTranslation();
  const { data } = useQuery({
    queryKey: [LAST_CHANGED, entityType, opts.entityId ?? null, ...keys],
    queryFn: () => api<LastChanged[]>(`/activity/last-changed?entityType=${entityType}${opts.entityId ? `&entityId=${opts.entityId}` : ''}${keys.map((k) => `&keys=${encodeURIComponent(k)}`).join('')}`),
    enabled: opts.enabled ?? true,
    retry: false,
  });
  const row = newest(data);
  return row ? t('activity.lastChanged', { name: row.userName ?? '—', when: fromNow(row.timestamp) }) : undefined;
}
