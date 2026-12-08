import { useEffect, useMemo, useRef, useState } from 'react';
import { Select } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/auth/AuthContext';
import { AssetPicker, type AssetOption } from '../AssetPicker';
import { placeFilter } from '../bilingualSearch';
import { locationOptions, useHierarchy } from '../LocationPicker';
import { rememberedAsset, siteBoxBehaviour } from './assetOptions';
import { initialSite, placeChange, type AssetScope, type PlaceAsset, type PlaceEdit, type PlaceMode, type PlaceValue } from './placeChange';

export type PlaceFieldsProps = {
  value: PlaceValue; onChange: (v: PlaceValue) => void; mode: PlaceMode;
  withLocation?: boolean; withAsset?: boolean; assetScope?: AssetScope; fixedSiteId?: string;
  assetLabel?: string; assetDescription?: string; excludeAssetId?: string; initialAsset?: AssetOption | null;
  errors?: Partial<Record<keyof PlaceValue, React.ReactNode>>; required?: boolean;
  onAssetPicked?: (a: AssetOption | null) => void;
  /** The help anchors of the site, location and asset boxes, each an object with one data-help key (0.44.0). */
  siteHelp?: { 'data-help'?: string }; locationHelp?: { 'data-help'?: string }; assetHelp?: { 'data-help'?: string };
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
  const [note, setNote] = useState<('location' | 'asset' | 'assetBySite')[]>([]);

  // Single-site start: form mode only, once, while the value's site is still empty.
  const started = useRef(false);
  useEffect(() => {
    if (started.current || !data || mode !== 'form' || fixedSiteId) return;
    started.current = true;
    const only = initialSite(data.sites, p.value);
    if (only) onChange({ ...p.value, siteId: only });
  }, [data, mode, fixedSiteId, p.value, onChange]);

  // The asset the rules judge (see rememberedAsset); its place is captured once per asset id.
  const captured = useRef(new Map<string, PlaceAsset>());
  const remembered: PlaceAsset | null = rememberedAsset(value, picked, p.initialAsset, captured.current, mode);

  const apply = (edit: PlaceEdit) => {
    const res = placeChange(value, edit, { locations, asset: remembered, mode, assetScope });
    onChange(res.value);
    // A site edit that empties the asset says "site"; a location edit says "location".
    // Emptying a filter's site (no site chosen) clears nothing worth a note.
    if (edit.kind === 'site' && !edit.siteId) setNote([]);
    else setNote(res.cleared.map((c) => (c === 'asset' && edit.kind === 'site' ? 'assetBySite' : c)));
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
  const noteFor = (f: 'location' | 'asset') => {
    if (f === 'location') return note.includes('location') ? t('place.clearedLocation', { location: terms.location, site: siteWord }) : undefined;
    if (note.includes('assetBySite')) return t('place.clearedAssetBySite', { asset: terms.asset, site: siteWord });
    return note.includes('asset') ? t('place.clearedAsset', { asset: terms.asset, location: locWord }) : undefined;
  };

  const site = fixedSiteId ? null : (
    <Select {...p.siteHelp} label={terms.site} data={siteOptions} value={value.siteId} searchable required={required} {...siteBoxBehaviour(mode)}
      error={p.errors?.siteId} onChange={(v) => apply({ kind: 'site', siteId: v })} nothingFoundMessage={t('common.noRecords')} />
  );
  const location = !withLocation ? null : (
    <Select {...p.locationHelp} label={terms.location} data={locData} value={value.locationId} searchable clearable filter={locFilter}
      description={p.errors?.locationId ? undefined : noteFor('location')} error={p.errors?.locationId}
      onChange={(v) => apply({ kind: 'location', locationId: v })} nothingFoundMessage={t('common.noRecords')}
      comboboxProps={{ width: 'max-content', position: 'bottom-start' }} maxDropdownHeight={320} />
  );
  const asset = !withAsset ? null : (
    <AssetPicker helpProps={p.assetHelp} label={p.assetLabel ?? terms.asset} value={value.assetId} excludeId={p.excludeAssetId} initial={p.initialAsset && p.initialAsset.id === value.assetId ? p.initialAsset : null}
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
