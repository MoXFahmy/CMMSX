import { useMemo, useRef, useState } from 'react';
import { Select, Text } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useInfiniteQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import { assetSubLine, flattenAssets } from './place/assetOptions';

/** 0.29.5: the place fields are optional, so an `initial` with only id, number and name stays valid. */
export type AssetOption = {
  id: string; assetNumber: string; name: string;
  siteId?: string; siteName?: string; locationId?: string | null; locationPath?: string | null;
  parentAssetId?: string | null; parentNumber?: string | null; depth?: number;
};
type Option = AssetOption;

const PAGE = 30;
const MORE = '__more';

export function AssetPicker({ value, onChange, onPick, label, description, excludeId, siteId, locationId, initial, error, helpProps }: {
  value: string | null; onChange: (v: string | null) => void; label: string; description?: string; excludeId?: string; initial?: Option | null; error?: React.ReactNode;
  /** Also receives the chosen asset's number, name and place (null when cleared). */
  onPick?: (o: Option | null) => void;
  /** Only offer assets of this site. */
  siteId?: string | null;
  /** Only offer assets at this location and below it. */
  locationId?: string | null;
  /** The help anchor of the box, passed by the screen as an object with one data-help key (0.44.0). */
  helpProps?: { 'data-help'?: string };
}) {
  const { t } = useTranslation();
  const [search, setSearch] = useState('');
  const [debounced] = useDebouncedValue(search, 250);
  const { data, fetchNextPage, hasNextPage } = useInfiniteQuery({
    queryKey: ['asset-lookup', debounced, excludeId, siteId ?? null, locationId ?? null],
    initialPageParam: 0,
    queryFn: ({ pageParam }) => get<Option[]>('/assets/lookup', { search: debounced, excludeId, siteId: siteId ?? undefined, locationId: locationId ?? undefined, offset: pageParam, limit: PAGE }),
    // A full page means there may be more.
    getNextPageParam: (last, all) => (last.length === PAGE ? all.length * PAGE : undefined),
  });
  const loaded = useMemo(() => flattenAssets(data?.pages ?? []), [data]);
  // "Show more" keeps the list open: Mantine closes it on every submit, so it is reopened from here.
  const [open, setOpen] = useState(false);
  const keepOpen = useRef(false);
  const options = useMemo(() => {
    const list = flattenAssets(data?.pages ?? [], initial);
    // A search hit comes back flat, so its parent is the only context besides the place.
    const searching = debounced.trim() !== '';
    const items: { value: string; label: string; depth?: number; sub?: string | null }[] = list.map((o) => ({
      value: o.id, label: `${o.assetNumber} · ${o.name}`, depth: o.depth ?? 0,
      sub: assetSubLine(o, { searching, withSite: !siteId }, (n) => t('place.inParent', { number: n })),
    }));
    if (hasNextPage) items.push({ value: MORE, label: t('place.showMore') });
    return items;
  }, [data, initial, hasNextPage, debounced, siteId, t]);
  return (
    <Select {...helpProps} label={label} description={description} data={options} value={value} searchable clearable
      onChange={(id) => {
        if (id === MORE) { keepOpen.current = true; void fetchNextPage(); return; } // never stored as the value
        onChange(id);
        onPick?.(id ? [...loaded, ...(initial ? [initial] : [])].find((o) => o.id === id) ?? null : null);
      }}
      renderOption={({ option }) => {
        const o = option as typeof options[number];
        return (
          <div style={{ paddingInlineStart: (o.depth ?? 0) * 12 }}>
            <Text size="sm" fw={o.value === MORE ? 600 : undefined}>{o.label}</Text>
            {o.sub && <Text size="xs" c="dimmed">{o.sub}</Text>}
          </div>
        );
      }}
      dropdownOpened={open} onDropdownOpen={() => setOpen(true)}
      onDropdownClose={() => { if (keepOpen.current) { keepOpen.current = false; return; } setOpen(false); }}
      searchValue={search} onSearchChange={setSearch} filter={({ options: o }) => o} error={error} nothingFoundMessage="—"
      comboboxProps={{ width: 'max-content', position: 'bottom-start' }} />
  );
}
