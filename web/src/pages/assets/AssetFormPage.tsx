import { useEffect, useMemo, useState } from 'react';
import { Button, Card, Center, Checkbox, Grid, Group, Loader, MultiSelect, NumberInput, Select, SimpleGrid, Stack, Text, TextInput, Textarea, Title, Tooltip } from '@mantine/core';
import { IconInfoCircle } from '@tabler/icons-react';
import { DateInput } from '@mantine/dates';
import { useForm } from '@mantine/form';
import { CostCentrePicker } from '@/components/CostCentrePicker';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get, post, put } from '@/api/client';
import { DAY_NAMES, WARRANTY_TYPES, type AssetDetail, type Category, type CustomField, type DayName, type PositionSource } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { CriticalityBadge } from '@/components/Badges';
import { PageHeader } from '@/components/PageHeader';
import { PlacePicker } from '@/components/place/PlacePicker';
import { fmtDate, fmtNumber, handleFormError, notifySuccess, toIsoDate } from '@/components/utils';
import { listDefault, listItems } from '@/components/listLabels';
import { BrandModelPicker, useAssetGroups } from '@/components/ReferencePickers';
import { pick } from '@/components/bilingual';
import { formKey } from '@/components/formInit';
import { isRating } from '@/components/specs';
import { isPosition, type LatLng } from '@/map/geo';
import { MAX_LINE_POINTS } from '@/map/linePoints';
import { mapsOn } from '@/map/mapsOn';
import { inheritedLine, positionLine, roughNote, samePair } from '@/map/position';
import { PickDialog, PositionButtons } from '@/pages/map/PositionButtons';
import { assetBody } from './assetBody';

type Values = {
  assetNumber: string; name: string; description: string; categoryId: string | null; siteId: string | null; locationId: string | null; parentAssetId: string | null;
  status: string; criticality: string; manufacturer: string; model: string; serialNumber: string; barcode: string; operationNumber: string;
  commissionedOn: Date | null; disposedOn: Date | null; purchasePrice: number | ''; currentValue: number | ''; salvageValue: number | '';
  expectedLifeYears: number | ''; downtimeCostPerHour: number | ''; warrantyType: string; warrantyExpiresOn: Date | null; warrantyNotes: string;
  notes: string; notesToTechnician: string; customFields: Record<string, string>; onlyWhenStopped: boolean;
  /** 0.28.0: the Arabic texts, as stored (blank clears). */
  nameAr: string; notesToTechnicianAr: string;
  runsHoursPerDay: number | ''; runsOn: DayName[]; costCentreId: string | null;
  /** 0.21.0: brand and model from the lists, and the asset's groups. */
  brandId: string | null; modelId: string | null; groupIds: string[];
  /** 0.24.0: a unit's end of life (its serial number is edited here too; its status and place are not). */
  endOfLifeOn: Date | null;
  /** 0.32.0: "Also on the plate", always sent as it stands ("" clears it). */
  nameplateText: string;
  /** 0.42.0: the position (the pair, how it was set, a phone's accuracy), and a linear asset's chainage (km) and line (`[lat, lng]` pairs, sent back as loaded). */
  latitude: number | ''; longitude: number | ''; positionSource: PositionSource | null; positionAccuracyM: number | null;
  startChainageKm: number | ''; endChainageKm: number | ''; linePoints: [number, number][] | null;
};

const empty: Values = {
  assetNumber: '', name: '', description: '', categoryId: null, siteId: null, locationId: null, parentAssetId: null, status: 'Active', criticality: 'Medium',
  manufacturer: '', model: '', serialNumber: '', barcode: '', operationNumber: '', commissionedOn: null, disposedOn: null, purchasePrice: '', currentValue: '',
  salvageValue: '', expectedLifeYears: '', downtimeCostPerHour: '', warrantyType: 'None', warrantyExpiresOn: null, warrantyNotes: '', notes: '', notesToTechnician: '', customFields: {}, onlyWhenStopped: false, nameAr: '', notesToTechnicianAr: '',
  runsHoursPerDay: 24, runsOn: [...DAY_NAMES], costCentreId: null, brandId: null, modelId: null, groupIds: [], endOfLifeOn: null,
  nameplateText: '', latitude: '', longitude: '', positionSource: null, positionAccuracyM: null, startChainageKm: '', endChainageKm: '', linePoints: null,
};

const d = (v?: string | null) => (v ? new Date(`${v}T00:00:00`) : null);
const n = (v?: number | null) => (v === undefined || v === null ? '' : v);

// The Save button is drawn twice (the header and the foot of the form): one literal (E31).
const SAVE_HELP = { 'data-help': 'asset.form.save' };

function Section({ title, children, helpProps }: { title: string; children: React.ReactNode; helpProps?: { 'data-help'?: string } }) {
  return <Card {...helpProps}><Title order={5} mb="md">{title}</Title><Stack gap="sm">{children}</Stack></Card>;
}

export function AssetFormPage() {
  const { t } = useTranslation();
  const { id } = useParams();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { me, terms, can } = useAuth();
  const { data: groups } = useAssetGroups();
  const editing = !!id;
  const { data: asset, isLoading } = useQuery({ queryKey: ['asset', id], queryFn: () => get<AssetDetail>(`/assets/${id}`), enabled: editing });
  const isUnit = !!asset?.partId; // 0.24.0: a unit's status and place change through the unit actions
  const parentId = params.get('parentId');
  const { data: parent } = useQuery({ queryKey: ['asset', parentId], queryFn: () => get<AssetDetail>(`/assets/${parentId}`), enabled: !!parentId && !editing });
  const { data: cats } = useQuery({ queryKey: ['categories'], queryFn: () => get<Category[]>('/asset-categories') });
  const { data: fields } = useQuery({ queryKey: ['custom-fields', 'Asset'], queryFn: () => get<CustomField[]>('/custom-fields', { entityType: 'Asset' }) });
  // A new asset's status and criticality, unless the organization hid them (0.21.0).
  const start = useMemo<Values>(() => ({ ...empty, status: listDefault('assetStatus', empty.status), criticality: listDefault('criticality', empty.criticality) }), []);
  const form = useForm<Values>({ initialValues: start });
  const currency = me?.tenant.settings.currency ?? 'USD';
  const auto = me?.tenant.settings.autoNumberAssets ?? true;
  const maps = mapsOn(me);
  const [drawing, setDrawing] = useState(false);

  useEffect(() => {
    if (asset) {
      form.setValues({
        assetNumber: asset.assetNumber, name: asset.name, description: asset.description ?? '', categoryId: asset.categoryId ?? null, siteId: asset.siteId,
        locationId: asset.locationId ?? null, parentAssetId: asset.parentAssetId ?? null, status: asset.status, criticality: asset.criticality,
        manufacturer: asset.manufacturer ?? '', model: asset.model ?? '', serialNumber: asset.serialNumber ?? '', barcode: asset.barcode ?? '', operationNumber: asset.operationNumber ?? '',
        commissionedOn: d(asset.commissionedOn), disposedOn: d(asset.disposedOn), purchasePrice: n(asset.purchasePrice), currentValue: n(asset.currentValue),
        salvageValue: n(asset.salvageValue), expectedLifeYears: n(asset.expectedLifeYears), downtimeCostPerHour: n(asset.downtimeCostPerHour),
        warrantyType: asset.warrantyType, warrantyExpiresOn: d(asset.warrantyExpiresOn), warrantyNotes: asset.warrantyNotes ?? '', notes: asset.notes ?? '',
        notesToTechnician: asset.notesToTechnician ?? '', nameAr: asset.nameAr ?? '', notesToTechnicianAr: asset.notesToTechnicianAr ?? '', onlyWhenStopped: asset.onlyWhenStopped ?? false, costCentreId: asset.costCentreId ?? null, brandId: asset.brandId ?? null, modelId: asset.modelId ?? null, groupIds: asset.groupIds ?? [], customFields: Object.fromEntries(Object.entries(asset.customFields ?? {}).map(([k, v]) => [k, v ?? ''])),
        runsHoursPerDay: asset.runsHoursPerDay ?? 24, runsOn: asset.runsOn ?? [...DAY_NAMES], endOfLifeOn: d(asset.endOfLifeOn ?? undefined),
        nameplateText: asset.nameplateText ?? '',
        latitude: n(asset.latitude), longitude: n(asset.longitude), positionSource: asset.positionSource ?? null, positionAccuracyM: asset.positionAccuracyM ?? null,
        startChainageKm: n(asset.startChainageKm), endChainageKm: n(asset.endChainageKm), linePoints: asset.linePoints ?? null,
      });
      form.resetDirty();
    } else if (parent) {
      form.setValues({ ...start, siteId: parent.siteId, locationId: parent.locationId ?? null, parentAssetId: parent.id, categoryId: parent.categoryId ?? null });
    } else if (!editing) {
      const siteId = params.get('siteId');
      if (siteId) form.setValues({ ...start, siteId, locationId: params.get('locationId') });
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [formKey(asset, parent)]);

  // 0.42.0: the position's words, and where the map dialog starts (the own point, else the one inherited).
  const own = form.values.latitude !== '' && form.values.longitude !== '' && isPosition(Number(form.values.latitude), Number(form.values.longitude));
  const inherited = !own ? (asset ?? parent)?.position : null;
  // Where an inherited point comes from: its own name for it, or (a new component) the parent asset's number.
  const inheritedFrom = inherited ? inherited.from ?? (asset ? null : parent?.assetNumber ?? null) : null;
  const here: LatLng | null = own ? { lat: Number(form.values.latitude), lng: Number(form.values.longitude) }
    : inherited ? { lat: inherited.lat, lng: inherited.lng } : null;
  const untouched = samePair(form.values, asset) && form.values.positionSource === (asset?.positionSource ?? null);
  const positionText = own ? positionLine({ positionSource: form.values.positionSource, positionAccuracyM: form.values.positionAccuracyM, positionSetAt: untouched ? asset?.positionSetAt : null }, t, fmtDate)
    : inherited && inheritedFrom ? inheritedLine(inheritedFrom, t) : null;
  const rough = own ? roughNote(form.values, t) : null;
  /** Typing in a box is a typed position (no accuracy). */
  const typed = (field: 'latitude' | 'longitude', v: number | string) => form.setValues({ [field]: v, positionSource: 'Typed', positionAccuracyM: null } as Partial<Values>);
  const chainage = (text: string) => (
    <Group gap={4} wrap="nowrap" component="span">{text}
      <Tooltip label={t('map.chainageTip')} multiline w={220} withArrow>
        <IconInfoCircle size={14} aria-label={t('map.chainageTip')} style={{ cursor: 'help' }} />
      </Tooltip>
    </Group>
  );
  const bothEnds = form.values.startChainageKm !== '' && form.values.endChainageKm !== '';

  const categoryId = form.values.categoryId;
  const applicable = useMemo(() => (fields ?? []).filter((f) => f.categoryIds.length === 0 || (categoryId && f.categoryIds.includes(categoryId))), [fields, categoryId]);
  const specFields = applicable.filter((f) => f.isSpecification);
  const otherFields = applicable.filter((f) => !f.isSpecification);

  const submit = form.onSubmit(async (v) => {
    const body = assetBody(v, { maps, isUnit, loaded: asset });
    try {
      const r = editing ? await put<{ id: string }>(`/assets/${id}`, body) : await post<{ id: string; assetNumber: string }>('/assets', body);
      notifySuccess(editing ? t('common.saved') : `${t('common.created')}: ${(r as { assetNumber?: string }).assetNumber ?? ''}`);
      await qc.invalidateQueries({ queryKey: ['assets'] });
      await qc.invalidateQueries({ queryKey: ['asset'] });
      await qc.invalidateQueries({ queryKey: ['hierarchy'] });
      await qc.invalidateQueries({ queryKey: ['dashboard'] });
      navigate(`/assets/${r.id}`, { replace: true });
    } catch (e) { handleFormError(form, e); }
  });

  if (editing && isLoading) return <Center h={300}><Loader /></Center>;
  const err = (k: string) => form.errors[k];
  const fieldInput = (f: CustomField) => {
    const props = { key: f.id, label: pick(f.label, f.labelAr), required: f.isRequired, error: err(`customFields.${f.key}`) };
    const val = form.values.customFields[f.key] ?? '';
    const setVal = (v: string) => form.setFieldValue('customFields', { ...form.values.customFields, [f.key]: v });
    // A rating (0.32.0) is typed as written on the plate: "15", "400/690" or "380-415", its unit after the box.
    if (isRating(f)) {
      return <TextInput {...props} value={val} onChange={(e) => setVal(e.currentTarget.value)} placeholder={t('assets.ratingHint')}
        rightSection={f.unit ? <Text fz="xs" c="dimmed">{f.unit}</Text> : undefined} rightSectionPointerEvents="none"
        rightSectionWidth={f.unit ? Math.max(36, f.unit.length * 9 + 16) : undefined} />;
    }
    switch (f.dataType) {
      case 'Number': return <NumberInput {...props} value={val === '' ? '' : Number(val)} onChange={(v) => setVal(v === '' ? '' : String(v))} />;
      case 'Date': return <DateInput {...props} value={val ? new Date(`${val}T00:00:00`) : null} onChange={(v) => setVal(toIsoDate(v) ?? '')} clearable valueFormat="DD MMM YYYY" />;
      case 'Select': return <Select {...props} data={f.options} value={val || null} onChange={(v) => setVal(v ?? '')} clearable />;
      case 'Boolean': return <Select {...props} data={[{ value: 'true', label: t('common.yes') }, { value: 'false', label: t('common.no') }]} value={val || null} onChange={(v) => setVal(v ?? '')} clearable />;
      case 'LongText': return <Textarea {...props} autosize minRows={2} value={val} onChange={(e) => setVal(e.currentTarget.value)} />;
      default: return <TextInput {...props} value={val} onChange={(e) => setVal(e.currentTarget.value)} />;
    }
  };

  return (
    <form onSubmit={submit}>
      <PageHeader title={editing ? `${t('assets.edit')} · ${asset?.assetNumber}` : t('assets.new')}
        crumbs={[{ label: terms.assets, to: '/assets' }, ...(editing ? [{ label: asset?.assetNumber ?? '', to: `/assets/${id}` }] : [])]}
        actions={<><Button variant="default" onClick={() => navigate(-1)}>{t('common.cancel')}</Button><Button {...SAVE_HELP} type="submit" loading={form.submitting}>{editing ? t('common.saveChanges') : t('common.create')}</Button></>} />
      <Grid gutter="lg">
        <Grid.Col span={{ base: 12, lg: 8 }}>
          <Stack gap="lg">
            <Section title={t('assets.general')}>
              <SimpleGrid cols={{ base: 1, sm: 3 }}>
                <TextInput data-help="asset.form.number" label={t('assets.number')} placeholder={auto && !editing ? 'Auto' : undefined} description={auto && !editing ? t('assets.numberHint') : undefined}
                  required={editing || !auto} {...form.getInputProps('assetNumber')} />
                <TextInput data-help="asset.form.name" label={t('common.name')} required style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} />
                <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={300} style={{ gridColumn: 'span 2' }} {...form.getInputProps('nameAr')} />
              </SimpleGrid>
              <SimpleGrid cols={{ base: 1, sm: 3 }}>
                <Select data-help="asset.form.category" label={t('assets.category')} data={(cats ?? []).filter((c) => c.isActive || c.id === form.values.categoryId).map((c) => ({ value: c.id, label: pick(c.name, c.nameAr) }))} searchable clearable {...form.getInputProps('categoryId')} />
                <Select data-help="asset.form.status" label={t('common.status')} required data={listItems('assetStatus', t, form.values.status)} disabled={isUnit} {...form.getInputProps('status')} />
                {/* 0.37.0: an assessed asset's level comes from the criticality assessment and the matrix; the server keeps it whatever this form sends. */}
                {asset?.assessed ? (
                  <Stack gap={4}>
                    <Text fz="sm" fw={500}>{t('criticality.label')}</Text>
                    <Group gap="xs"><CriticalityBadge value={asset.criticality} /></Group>
                    <Text fz="xs" c="dimmed">{t('assetHealth.levelSetByAssessment')}</Text>
                  </Stack>
                ) : (
                  <Select data-help="asset.form.criticality" label={t('criticality.label')} required data={listItems('criticality', t, form.values.criticality)} {...form.getInputProps('criticality')} />
                )}
              </SimpleGrid>
              <Textarea label={t('common.description')} autosize minRows={2} {...form.getInputProps('description')} />
            </Section>
            {isUnit && <Section title={t('units.unitCard')}>
              <Text fz="sm" c="dimmed">{t('units.placeLocked')}</Text>
              <DateInput label={t('units.endOfLife')} valueFormat="DD MMM YYYY" clearable {...form.getInputProps('endOfLifeOn')} />
            </Section>}
            {!isUnit && <Section title={t('assets.placement')}>
              <PlacePicker locationHelp={{ 'data-help': 'asset.form.location' }} assetHelp={{ 'data-help': 'asset.form.parent' }} mode="form" assetScope="site" assetLabel={t('assets.parent')} assetDescription={t('assets.parentHint')} excludeAssetId={id}
                value={{ siteId: form.values.siteId, locationId: form.values.locationId, assetId: form.values.parentAssetId }}
                onChange={(pv) => form.setValues({ siteId: pv.siteId, locationId: pv.locationId, parentAssetId: pv.assetId })}
                errors={{ siteId: err('siteId'), locationId: err('locationId'), assetId: err('parentAssetId') }}
                initialAsset={asset?.parentAsset ?? (parent ? { id: parent.id, assetNumber: parent.assetNumber, name: parent.name } : null)} />
              <CostCentrePicker value={form.values.costCentreId} onChange={(v) => form.setFieldValue('costCentreId', v)} siteId={form.values.siteId}
                description={t('costCentres.assetHint')} error={err('costCentreId')} />
            </Section>}
            {maps && !isUnit && <Section helpProps={{ 'data-help': 'asset.form.position' }} title={t('map.position')}>
              <SimpleGrid cols={2}>
                <NumberInput label={t('locations.latitude')} decimalScale={6} min={-90} max={90} {...form.getInputProps('latitude')} onChange={(v) => typed('latitude', v)} />
                <NumberInput label={t('locations.longitude')} decimalScale={6} min={-180} max={180} {...form.getInputProps('longitude')} onChange={(v) => typed('longitude', v)} />
              </SimpleGrid>
              {positionText && <Text fz="sm" c="dimmed">{positionText}</Text>}
              {rough && <Text fz="xs" c="dimmed">{rough}</Text>}
              <PositionButtons pickHelp={{ 'data-help': 'asset.form.pick-map' }} gps start={here} siteId={form.values.siteId} hasPosition={form.values.latitude !== '' || form.values.longitude !== ''}
                onPicked={(p) => form.setValues({ latitude: p.lat, longitude: p.lng, positionSource: p.source, positionAccuracyM: p.accuracyM })}
                onClear={() => form.setValues({ latitude: '', longitude: '', positionSource: null, positionAccuracyM: null })} />
            </Section>}
            {maps && !isUnit && <Section title={t('map.linearAsset')}>
              <SimpleGrid cols={2}>
                <NumberInput label={chainage(t('map.startKm'))} decimalScale={3} min={0} max={99999.999} {...form.getInputProps('startChainageKm')} />
                <NumberInput label={chainage(t('map.endKm'))} decimalScale={3} min={0} max={99999.999} {...form.getInputProps('endChainageKm')} />
              </SimpleGrid>
              <Group gap="sm">
                <Button size="xs" variant="default" disabled={!bothEnds} onClick={() => setDrawing(true)}>{t('map.drawLine')}</Button>
                {form.values.linePoints && <Text fz="xs" c="dimmed">{t('map.pointCount', { n: form.values.linePoints.length, max: fmtNumber(MAX_LINE_POINTS) })}</Text>}
              </Group>
              <PickDialog opened={drawing} onClose={() => setDrawing(false)} mode="line" start={here} siteId={form.values.siteId} points={form.values.linePoints ?? []}
                onPick={(r) => { if (Array.isArray(r)) form.setFieldValue('linePoints', r.length > 0 ? r : null); }} />
            </Section>}
            <Section title={t('assets.identification')}>
              <BrandModelPicker brandId={form.values.brandId} modelId={form.values.modelId} canAdd={can(P.assetsEdit)}
                onChange={(b, mo) => form.setValues({ brandId: b, modelId: mo })} errors={{ brand: err('brandId'), model: err('modelId') }} />
              <MultiSelect label={t('assetGroups.title')} description={t('assetGroups.assetHint')} searchable clearable
                data={(groups ?? []).filter((g) => form.values.groupIds.includes(g.id) || (g.isActive && (!g.siteId || g.siteId === form.values.siteId)))
                  .map((g) => ({ value: g.id, label: `${g.code} · ${g.name}` }))}
                value={form.values.groupIds} onChange={(v) => form.setFieldValue('groupIds', v)} error={err('groupIds')} />
              <SimpleGrid cols={{ base: 1, sm: 3 }}>
                <TextInput label={t('assets.serialNumber')} {...form.getInputProps('serialNumber')} />
                <TextInput label={t('assets.barcode')} {...form.getInputProps('barcode')} />
                <TextInput label={t('assets.operationNumber')} {...form.getInputProps('operationNumber')} />
              </SimpleGrid>
            </Section>
            <Section title={t('assets.specifications')}>
              {specFields.length > 0 && <SimpleGrid cols={{ base: 1, sm: 2 }}>{specFields.map(fieldInput)}</SimpleGrid>}
              <Textarea label={t('nameplate.alsoOnPlate')} description={t('nameplate.alsoHint')} autosize minRows={2} maxLength={4000}
                {...form.getInputProps('nameplateText')} />
            </Section>
            {otherFields.length > 0 && (
              <Section title={t('assets.otherFields')}>
                <SimpleGrid cols={{ base: 1, sm: 2 }}>{otherFields.map(fieldInput)}</SimpleGrid>
              </Section>
            )}
          </Stack>
        </Grid.Col>
        <Grid.Col span={{ base: 12, lg: 4 }}>
          <Stack gap="lg">
            <Section title={t('assets.financial')}>
              <SimpleGrid cols={2}>
                <DateInput label={t('assets.commissionedOn')} clearable valueFormat="DD MMM YYYY" {...form.getInputProps('commissionedOn')} />
                <DateInput label={t('assets.disposedOn')} clearable valueFormat="DD MMM YYYY" {...form.getInputProps('disposedOn')} />
              </SimpleGrid>
              <NumberInput label={t('assets.purchasePrice')} prefix={`${currency} `} thousandSeparator min={0} {...form.getInputProps('purchasePrice')} />
              <SimpleGrid cols={2}>
                <NumberInput label={t('assets.currentValue')} thousandSeparator min={0} {...form.getInputProps('currentValue')} />
                <NumberInput label={t('assets.salvageValue')} thousandSeparator min={0} {...form.getInputProps('salvageValue')} />
                <NumberInput label={t('assets.expectedLife')} min={0} decimalScale={1} {...form.getInputProps('expectedLifeYears')} />
                <NumberInput label={t('assets.downtimeCost')} thousandSeparator min={0} {...form.getInputProps('downtimeCostPerHour')} />
              </SimpleGrid>
            </Section>
            <Section title={t('downtime.runningTime')}>
              <SimpleGrid cols={{ base: 1, sm: 2 }}>
                <NumberInput label={t('downtime.runsHoursPerDay')} description={t('downtime.runsHint')} min={0.5} max={24} step={0.5} decimalScale={2} {...form.getInputProps('runsHoursPerDay')} />
                <MultiSelect label={t('downtime.runsOn')} data={DAY_NAMES.map((d) => ({ value: d, label: t(`pm.days.${d}`) }))} {...form.getInputProps('runsOn')} />
              </SimpleGrid>
            </Section>
            <Section title={t('assets.warranty')}>
              <Select label={t('assets.warrantyType')} data={WARRANTY_TYPES.map((w) => ({ value: w, label: t(`warrantyType.${w}`) }))} {...form.getInputProps('warrantyType')} />
              {form.values.warrantyType !== 'None' && <>
                <DateInput label={t('assets.warrantyExpires')} clearable valueFormat="DD MMM YYYY" {...form.getInputProps('warrantyExpiresOn')} />
                <Textarea label={t('assets.warrantyNotes')} autosize minRows={2} {...form.getInputProps('warrantyNotes')} />
              </>}
            </Section>
            <Section title={t('common.notes')}>
              <Textarea label={t('assets.notesToTechnician')} autosize minRows={2} {...form.getInputProps('notesToTechnician')} />
              <Textarea label={t('bilingual.notesAr')} dir="rtl" autosize minRows={2} {...form.getInputProps('notesToTechnicianAr')} />
              <Checkbox label={t('accessWindows.maintainOnlyWhenStopped')} description={t('accessWindows.maintainOnlyWhenStoppedHint')} {...form.getInputProps('onlyWhenStopped', { type: 'checkbox' })} />
              <Textarea label={t('common.notes')} autosize minRows={3} {...form.getInputProps('notes')} />
            </Section>
          </Stack>
        </Grid.Col>
      </Grid>
      <Group justify="flex-end" mt="lg"><Button variant="default" onClick={() => navigate(-1)}>{t('common.cancel')}</Button><Button {...SAVE_HELP} type="submit" loading={form.submitting}>{editing ? t('common.saveChanges') : t('common.create')}</Button></Group>
    </form>
  );
}
