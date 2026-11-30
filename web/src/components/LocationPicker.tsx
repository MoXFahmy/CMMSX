import { useQuery } from '@tanstack/react-query';
import { get } from '@/api/client';
import type { Hierarchy, HierarchyLocation } from '@/api/types';

export function useHierarchy() {
  return useQuery({ queryKey: ['hierarchy'], queryFn: () => get<Hierarchy>('/locations/hierarchy'), staleTime: 60_000 });
}

/** Flattens the location tree of one site into depth-first ordered options with full path labels. */
export function locationOptions(locations: HierarchyLocation[], siteId: string | null, excludeSubtreeOf?: string) {
  if (!siteId) return [];
  const bySite = locations.filter((l) => l.siteId === siteId);
  const ids = new Set(bySite.map((l) => l.id));
  const children = new Map<string | null, HierarchyLocation[]>();
  for (const l of bySite) {
    // A place whose parent isn't listed (someone limited to a branch can't see above it) is a top place.
    const k = l.parentId && ids.has(l.parentId) ? l.parentId : null;
    children.set(k, [...(children.get(k) ?? []), l]);
  }
  const out: { value: string; label: string; otherName: string | null }[] = [];
  const walk = (parent: string | null, trail: string[]) => {
    for (const l of (children.get(parent) ?? []).sort((a, b) => a.name.localeCompare(b.name))) {
      if (l.id === excludeSubtreeOf) continue;
      const path = [...trail, l.name];
      out.push({ value: l.id, label: path.join(' › ') + (l.isActive ? '' : ' (inactive)'), otherName: l.otherName ?? null });
      walk(l.id, path);
    }
  };
  walk(null, []);
  return out;
}
