import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { get } from '@/api/client';
import type { Paged, WorkOrderListItem } from '@/api/types';
import type { LatLng } from '@/map/geo';
import type { AssetPointRow, ColourBy, LineRow, PermitPointRow, PlaceRow, WorkPointRow } from '@/map/layers';
import type { WorkFilters } from './mapList';
import type { RoundRow } from './mapSources';

/**
 * 0.42.0 (§3): the Map page's answers. Each layer is fetched only while its tab is open (and the person may see it); the answers carry ETags,
 * so a refetch of an unchanged layer is a 304. `useJobDetails` fills the area-give list with what the compact work answer leaves out.
 */
export type MapAnswer = { notOnMap: number; truncated: boolean };
export type AssetsAnswer = MapAnswer & { points: AssetPointRow[]; places: PlaceRow[]; lines: LineRow[] };
export type WorkAnswer = MapAnswer & { points: WorkPointRow[]; rounds: RoundRow[] };
export type PermitsAnswer = MapAnswer & { points: PermitPointRow[] };
export type NearAnswer = {
  assets: { id: string; number: string; name: string; distanceM: number }[];
  location: { id: string; name: string; distanceM: number } | null;
  site: { id: string; name: string } | null;
};

const STALE = 30_000;

export function useMapAssets(siteId: string | null, colour: ColourBy, enabled = true) {
  return useQuery({
    queryKey: ['map', 'assets', siteId, colour],
    queryFn: () => get<AssetsAnswer>('/map/assets', { siteId: siteId ?? undefined, colour }),
    enabled, staleTime: STALE,
  });
}

/** The work answer's query: lists as commas, nothing for "all" and the switches that are off. */
export const workQuery = (f: WorkFilters) => ({
  siteId: f.siteId ?? undefined, due: f.due === 'all' ? undefined : f.due, type: f.type.join(',') || undefined, priority: f.priority.join(',') || undefined,
  tradeId: f.tradeId ?? undefined, teamId: f.teamId ?? undefined, employeeId: f.employeeId ?? undefined, unassigned: f.unassigned || undefined,
});

export function useMapWork(filters: WorkFilters, enabled = true) {
  return useQuery({ queryKey: ['map', 'work', filters], queryFn: () => get<WorkAnswer>('/map/work', workQuery(filters)), enabled, staleTime: STALE });
}

export function useMapPermits(siteId: string | null, enabled = true) {
  return useQuery({ queryKey: ['map', 'permits', siteId], queryFn: () => get<PermitsAnswer>('/map/permits', { siteId: siteId ?? undefined }), enabled, staleTime: STALE });
}

/** What is near a tapped spot (assets within 100 m, the nearest location, the site). */
export function useNear(point: LatLng | null) {
  return useQuery({
    queryKey: ['map', 'near', point?.lat, point?.lng],
    queryFn: () => get<NearAnswer>('/map/near', { lat: point!.lat, lng: point!.lng }),
    enabled: !!point,
  });
}

/** A selected job as the area-give list shows it. */
export type JobDetail = { id: string; number: string; title: string; assetNumber: string | null; assignees: string[]; dueDate: string | null };

/** Pages of the work order list (500 a page, at most 10) until every id is found: the map's own filters keep it to the selected jobs' list. */
const MAX_PAGES = 10;

export function useJobDetails(ids: string[], filters: WorkFilters): Map<string, JobDetail> {
  const key = [...ids].sort().join(',');
  const { data } = useQuery({
    queryKey: ['map', 'job-details', key, filters],
    enabled: ids.length > 0,
    staleTime: STALE,
    queryFn: async () => {
      const wanted = new Set(ids);
      const found = new Map<string, JobDetail>();
      const f = workQuery(filters);
      for (let page = 1; page <= MAX_PAGES && found.size < wanted.size; page++) {
        const r = await get<Paged<WorkOrderListItem>>('/work-orders', {
          siteId: f.siteId, type: f.type, priority: f.priority, tradeId: f.tradeId, teamId: f.teamId, assigneeId: f.employeeId, unassigned: f.unassigned,
          activeOnly: true, sort: 'number', dir: 'asc', page, pageSize: 500,
        });
        for (const w of r.items)
          if (wanted.has(w.id)) found.set(w.id, { id: w.id, number: w.number, title: w.title, assetNumber: w.assetNumber ?? null, assignees: w.assignees, dueDate: w.dueDate ?? null });
        if (page * r.pageSize >= r.total) break;
      }
      return found;
    },
  });
  return useMemo(() => data ?? new Map(), [data]);
}
