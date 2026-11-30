import { useEffect, useMemo, useRef, useState } from 'react';
import { Select } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/auth/AuthContext';
import { AssetPicker, type AssetOption } from '../AssetPicker';
import { placeFilter } from '../bilingualSearch';
import { locationOptions, useHierarchy } from '../LocationPicker';
import { initialSite, placeChange, type AssetScope, type PlaceAsset, type PlaceEdit, type PlaceMode, type PlaceValue } from './placeChange';

export type PlaceFieldsProps = {
  value: PlaceValue; onChange: (v: PlaceValue) => void; mode: PlaceMode;
  withLocation?: boolean; withAsset?: boolean; assetScope?: AssetScope; fixedSiteId?: string;
  assetLabel?: string; assetDescription?: string; excludeAssetId?: string; initialAsset?: AssetOption | null;
  errors?: Partial<Record<keyof PlaceValue, React.ReactNode>>; required?: boolean;
  onAssetPicked?: (a: AssetOption | null) => void;
};

/**
 * 0.29.5: site, location and asset boxes that stay linked (rules in placeChange).
 * Only a person's edit may change the value, plus the single-site start while the site is empty:
 * a refetch or a language switch never clears or refills a field.
 */
export function usePlaceFields(p: PlaceFieldsProps): { site: React.ReactNode; location: React.ReactNode; asset: React.ReactNode } {
  const { mode, withLocation = true, withAsset = true, assetScope = 'location', fixedSiteId, onChange } = p;
  const required = p.required ?? mode === 'form';
  const { t } = useTranslation();
  const { terms } = useAuth();
  const { data } = useHierarchy();
  const value: PlaceValue = fixedSiteId ? { ...p.value, siteId: fixedSiteId } : p.value;
  const locations = useMemo(() => data?.locations ?? [], [data]);
  const [picked, setPicked] = useState<AssetOption | null>(null);
  const [note, setNote] = useState<('location' | 'asset')[]>([]);

  // Single-site start: form mode only, once, while the value's site is still empty.
  const started = useRef(false);
  useEffect(() => {
    if (started.current || !data || mode !== 'form' || fixedSiteId) return;
    started.current = true;
    const only = initialSite(data.sites, p.value);
    if (only) onChange({ ...p.value, siteId: only });
  }, [data, mode, fixedSiteId, p.value, onChange]);

  // The asset the rules judge: always present while an asset is chosen (placeChange keeps one it cannot judge).
  const remembered: PlaceAsset | null = useMemo(() => {
    if (!value.assetId) return null;
    const src = picked?.id === value.assetId ? picked : p.initialAsset?.id === value.assetId ? p.initialAsset : null;
    return {
      id: value.assetId,
      siteId: src?.siteId ?? value.siteId ?? '',
      locationId: src && src.locationId !== undefined ? src.locationId : value.locationId,
    };
  }, [value.assetId, value.siteId, value.locationId, picked, p.initialAsset]);

  const apply = (edit: PlaceEdit) => {
    const res = placeChange(value, edit, { locations, asset: remembered, mode, assetScope });
    onChange(res.value);
    setNote(res.cleared);
    if (res.value.assetId === null) { setPicked(null); if (value.assetId) p.onAssetPicked?.(null); }
  };

  const siteOptions = useMemo(() => (data?.sites ?? []).map((s) => ({ value: s.id, label: `${s.name} (${s.code})` })), [data]);
  const locOptions = useMemo(() => {
    if (value.siteId) return locationOptions(locations, value.siteId);
    // No site yet: every visible site's places, each labelled with its site.
    return (data?.sites ?? []).flatMap((s) => locationOptions(locations, s.id).map((o) => ({ ...o, label: `${s.name} › ${o.label}` })));
  }, [data, locations, value.siteId]);
  const locFilter = useMemo(() => placeFilter(new Map(locOptions.map((o) => [o.value, o.otherName]))), [locOptions]);
  const locData = useMemo(() => locOptions.map(({ value: v, label }) => ({ value: v, label })), [locOptions]);

  const siteWord = terms.site.toLowerCase();
  const locWord = terms.location.toLowerCase();
  const noteFor = (f: 'location' | 'asset') => !note.includes(f) ? undefined
    : f === 'location' ? t('place.clearedLocation', { location: terms.location, site: siteWord })
      : t('place.clearedAsset', { asset: terms.asset, location: locWord });

  const site = fixedSiteId ? null : (
    <Select label={terms.site} data={siteOptions} value={value.siteId} searchable required={required} clearable={mode === 'filter'}
      error={p.errors?.siteId} onChange={(v) => apply({ kind: 'site', siteId: v })} nothingFoundMessage={t('common.noRecords')} />
  );
  const location = !withLocation ? null : (
    <Select label={terms.location} data={locData} value={value.locationId} searchable clearable filter={locFilter}
      description={p.errors?.locationId ? undefined : noteFor('location')} error={p.errors?.locationId}
      onChange={(v) => apply({ kind: 'location', locationId: v })} nothingFoundMessage={t('common.noRecords')}
      comboboxProps={{ width: 'max-content', position: 'bottom-start' }} maxDropdownHeight={320} />
  );
  const asset = !withAsset ? null : (
    <AssetPicker label={p.assetLabel ?? terms.asset} value={value.assetId} excludeId={p.excludeAssetId} initial={p.initialAsset}
      siteId={value.siteId} locationId={assetScope === 'location' ? value.locationId : undefined}
      description={p.errors?.assetId ? undefined : noteFor('asset') ?? p.assetDescription} error={p.errors?.assetId}
      onChange={() => { /* the edit is applied in onPick, with the asset's place */ }}
      onPick={(o) => {
        setPicked(o);
        if (!o) { apply({ kind: 'asset', asset: null }); return; }
        apply({ kind: 'asset', asset: { id: o.id, siteId: o.siteId ?? value.siteId ?? '', locationId: o.locationId !== undefined ? o.locationId : value.locationId } });
        p.onAssetPicked?.(o);
      }} />
  );
  return { site, location, asset };
}
