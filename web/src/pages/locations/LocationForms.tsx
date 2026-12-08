import { Accordion, Button, Checkbox, Group, Modal, MultiSelect, NumberInput, Select, SimpleGrid, Stack, Text, TextInput, Textarea } from '@mantine/core';
import { useForm } from '@mantine/form';
import { CostCentrePicker } from '@/components/CostCentrePicker';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useEffect, useMemo, useState } from 'react';
import { get, post, put } from '@/api/client';
import { WorkingHoursEditor, organizationHours } from '@/components/WorkingHoursEditor';
import type { WorkingDay } from '@/components/workingHours';
import { LOCATION_TYPES, type LocationDetail, type Site } from '@/api/types';
import { isPosition, type LatLng } from '@/map/geo';
import { mapsOn } from '@/map/mapsOn';
import { positionLine, roughNote, samePair } from '@/map/position';
import { PositionButtons } from '@/pages/map/PositionButtons';
import { locationBody, type LocationValues } from './locationBody';
import { P, useAuth } from '@/auth/AuthContext';
import { LAST_CHANGED, useLastChanged } from '@/pages/settings/useLastChanged';
import { locationOptions, useHierarchy } from '@/components/LocationPicker';
import { fmtDate, handleFormError, notifySuccess } from '@/components/utils';
import { listItems } from '@/components/listLabels';
import { requestRecipientOptions } from '@/pages/settings/recipientOptions';

export function SiteFormModal({ opened, onClose, site, onSaved }: { opened: boolean; onClose: () => void; site?: Site | null; onSaved?: (id: string) => void }) {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const qc = useQueryClient();
  const { me, can } = useAuth();
  const maps = mapsOn(me);
  const [picking, setPicking] = useState(false);
  // "Last changed by" for this site's own settings, from the activity log (0.30.0); only for those who may read the log.
  const lastChanged = useLastChanged('Site', ['site.*'], { entityId: site?.id, enabled: opened && !!site && can(P.settingsManage) });
  const blankSettings = { assetNumberPrefix: '', workOrderNumberPrefix: '', workRequestNumberPrefix: '', purchaseOrderNumberPrefix: '', defaultStoreId: null as string | null,
    requestRecipientIds: [] as string[], purchaseRequestRecipientIds: [] as string[], purchaseRequestNumberPrefix: '', emailSenderName: '', workingHours: null as WorkingDay[] | null };
  const form = useForm({
    initialValues: { code: '', name: '', address: '', city: '', country: '', timeZone: '', latitude: '' as number | '', longitude: '' as number | '', notes: '', isActive: true,
      settings: blankSettings },
  });
  // Pickers for the site's own settings (0.9.0); each list may be closed to this person (no access to stores or users): then it's empty.
  const { data: stores } = useQuery({ queryKey: ['stores'], queryFn: () => get<{ id: string; code: string; name: string; siteId: string; isActive: boolean }[]>('/stores'),
    enabled: opened && !!site, retry: false });
  const { data: people } = useQuery({ queryKey: ['users-lookup'], queryFn: () => get<{ id: string; fullName: string; email: string }[]>('/users/lookup'), enabled: opened, retry: false });
  // The request recipients are offered only from people who can view requests; those already chosen stay, marked (0.10.0).
  const { data: viewers } = useQuery({ queryKey: ['users-lookup', 'request-viewers'], queryFn: () => get<{ id: string; fullName: string }[]>('/users/lookup', { requestViewers: 'true' }), enabled: opened, retry: false });
  useEffect(() => {
    if (!opened) return;
    form.setValues(site ? {
      code: site.code, name: site.name, address: site.address ?? '', city: site.city ?? '', country: site.country ?? '', timeZone: site.timeZone ?? '',
      latitude: site.latitude ?? '', longitude: site.longitude ?? '', notes: site.notes ?? '', isActive: site.isActive,
      settings: {
        assetNumberPrefix: site.settings?.assetNumberPrefix ?? '', workOrderNumberPrefix: site.settings?.workOrderNumberPrefix ?? '',
        workRequestNumberPrefix: site.settings?.workRequestNumberPrefix ?? '', purchaseOrderNumberPrefix: site.settings?.purchaseOrderNumberPrefix ?? '',
        defaultStoreId: site.settings?.defaultStoreId ?? null, requestRecipientIds: site.settings?.requestRecipientIds ?? [], purchaseRequestRecipientIds: site.settings?.purchaseRequestRecipientIds ?? [],
        purchaseRequestNumberPrefix: site.settings?.purchaseRequestNumberPrefix ?? '', emailSenderName: site.settings?.emailSenderName ?? '',
        workingHours: site.settings?.workingHours ?? null,
      },
    } : { code: '', name: '', address: '', city: '', country: '', timeZone: '', latitude: '', longitude: '', notes: '', isActive: true, settings: blankSettings });
    form.resetDirty();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [opened, site]);
  const submit = form.onSubmit(async (v) => {
    const body = { ...v, latitude: v.latitude === '' ? null : v.latitude, longitude: v.longitude === '' ? null : v.longitude, rowVersion: site?.rowVersion };
    try {
      const r = site ? await put<{ id: string }>(`/sites/${site.id}`, body) : await post<{ id: string }>('/sites', body);
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['hierarchy'] });
      await qc.invalidateQueries({ queryKey: ['site'] });
      await qc.invalidateQueries({ queryKey: [LAST_CHANGED] });
      onSaved?.(r.id);
      onClose();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened={opened} onClose={onClose} closeOnEscape={!picking} title={site ? t('locations.editSite') : t('locations.newSite')} size="lg">
      <form onSubmit={submit}>
        <Stack>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput data-help="loc.site.code" label={t('common.code')} required maxLength={50} {...form.getInputProps('code')} />
            <TextInput data-help="loc.site.name" label={`${terms.site} ${t('common.name').toLowerCase()}`} required style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} />
          </SimpleGrid>
          <TextInput label={t('locations.address')} {...form.getInputProps('address')} />
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput label={t('locations.city')} {...form.getInputProps('city')} />
            <TextInput label={t('locations.country')} {...form.getInputProps('country')} />
            <TextInput data-help="loc.site.time-zone" label={t('locations.timeZone')} placeholder="Africa/Cairo" {...form.getInputProps('timeZone')} />
          </SimpleGrid>
          <SimpleGrid cols={2}>
            <NumberInput label={t('locations.latitude')} decimalScale={6} min={-90} max={90} {...form.getInputProps('latitude')} />
            <NumberInput label={t('locations.longitude')} decimalScale={6} min={-180} max={180} {...form.getInputProps('longitude')} />
          </SimpleGrid>
          {maps && <PositionButtons pickHelp={{ 'data-help': 'loc.site.pick-map' }} hasPosition={false} siteId={site?.id} onPicking={setPicking}
            start={isPosition(Number(form.values.latitude), Number(form.values.longitude)) && form.values.latitude !== '' && form.values.longitude !== ''
              ? { lat: Number(form.values.latitude), lng: Number(form.values.longitude) } : null}
            onPicked={(p) => form.setValues({ latitude: p.lat, longitude: p.lng })} />}
          <Textarea label={t('common.notes')} autosize minRows={2} {...form.getInputProps('notes')} />
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Accordion variant="contained" chevronPosition="left">
            <Accordion.Item value="settings">
              <Accordion.Control><Text fw={500} fz="sm">{t('siteSettings.title', { site: terms.site.toLowerCase() })}</Text>
                <Text c="dimmed" fz="xs">{t('siteSettings.hint')}</Text></Accordion.Control>
              <Accordion.Panel>
                <Stack>
                  {lastChanged && <Text c="dimmed" fz="xs" data-testid="site-last-changed">{lastChanged}</Text>}
                  <SimpleGrid cols={{ base: 1, sm: 2 }}>
                    <TextInput label={t('siteSettings.woPrefix')} placeholder={me?.tenant.settings.workOrderNumberPrefix} maxLength={20} {...form.getInputProps('settings.workOrderNumberPrefix')} />
                    <TextInput label={t('siteSettings.wrPrefix')} placeholder={me?.tenant.settings.workRequestNumberPrefix} maxLength={20} {...form.getInputProps('settings.workRequestNumberPrefix')} />
                    <TextInput label={t('siteSettings.poPrefix')} placeholder={me?.tenant.settings.purchaseOrderNumberPrefix} maxLength={20} {...form.getInputProps('settings.purchaseOrderNumberPrefix')} />
                    <TextInput label={t('siteSettings.prPrefix')} placeholder={me?.tenant.settings.purchaseRequestNumberPrefix ?? 'PR-'} maxLength={20} {...form.getInputProps('settings.purchaseRequestNumberPrefix')} />
                    <TextInput label={t('siteSettings.assetPrefix', { asset: terms.asset })} placeholder={me?.tenant.settings.assetNumberPrefix} maxLength={20}
                      {...form.getInputProps('settings.assetNumberPrefix')} />
                  </SimpleGrid>
                  <Text c="dimmed" fz="xs">{t('siteSettings.prefixHint')}</Text>
                  <Select label={t('siteSettings.defaultStore')} description={site ? t('siteSettings.defaultStoreHint') : t('siteSettings.saveFirst')} clearable disabled={!site}
                    data={(stores ?? []).filter((x) => x.siteId === site?.id && (x.isActive || x.id === form.values.settings.defaultStoreId)).map((x) => ({ value: x.id, label: `${x.code} · ${x.name}` }))}
                    {...form.getInputProps('settings.defaultStoreId')} />
                  <MultiSelect label={t('siteSettings.recipients')} description={t('siteSettings.recipientsHint')} searchable clearable
                    data={requestRecipientOptions(viewers, people, form.values.settings.requestRecipientIds, (name) => t('requestTypes.cannotView', { name }))} {...form.getInputProps('settings.requestRecipientIds')} />
                  <MultiSelect label={t('siteSettings.prRecipients')} description={t('siteSettings.prRecipientsHint')} searchable clearable
                    data={(people ?? []).map((u) => ({ value: u.id, label: u.fullName }))} {...form.getInputProps('settings.purchaseRequestRecipientIds')} />
                  <TextInput label={t('siteSettings.senderName')} description={t('siteSettings.senderNameHint')} placeholder={me?.tenant.name} maxLength={100}
                    {...form.getInputProps('settings.emailSenderName')} />
                  <div><Text fw={500} fz="sm">{t('hours.site', { site: terms.site.toLowerCase() })}</Text><Text c="dimmed" fz="xs">{t('hours.siteHint')}</Text></div>
                  <WorkingHoursEditor value={form.values.settings.workingHours} onChange={(v) => form.setFieldValue('settings.workingHours', v)}
                    inheritLabel={t('hours.useOrganization')} inherited={me ? organizationHours(me.tenant.settings) : []} error={form.errors['settings.workingHours']} />
                </Stack>
              </Accordion.Panel>
            </Accordion.Item>
          </Accordion>
          <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="loc.site.save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack>
      </form>
    </Modal>
  );
}

type LocInit = { siteId: string; parentId?: string | null };

export function LocationFormModal({ opened, onClose, location, init, onSaved }: { opened: boolean; onClose: () => void; location?: LocationDetail | null; init?: LocInit; onSaved?: (id: string) => void }) {
  const { t } = useTranslation();
  const { terms, me } = useAuth();
  const qc = useQueryClient();
  const { data: h } = useHierarchy();
  const maps = mapsOn(me);
  const [picking, setPicking] = useState(false);
  const form = useForm<LocationValues>({
    initialValues: {
      siteId: '' as string | null, parentId: null as string | null, code: '', name: '', type: 'Space' as string | null, criticality: 'Medium' as string | null,
      description: '', notesToTechnician: '', nameAr: '', notesToTechnicianAr: '', latitude: '' as number | '', longitude: '' as number | '', isActive: true, costCentreId: null as string | null,
      positionSource: null, positionAccuracyM: null,
    },
  });
  useEffect(() => {
    if (!opened) return;
    form.setValues(location ? {
      siteId: location.siteId, parentId: location.parentId ?? null, code: location.code, name: location.name, type: location.type, criticality: location.criticality,
      description: location.description ?? '', notesToTechnician: location.notesToTechnician ?? '', nameAr: location.nameAr ?? '', notesToTechnicianAr: location.notesToTechnicianAr ?? '', latitude: location.latitude ?? '', longitude: location.longitude ?? '', isActive: location.isActive,
      costCentreId: location.costCentreId ?? null, positionSource: location.positionSource ?? null, positionAccuracyM: location.positionAccuracyM ?? null,
    } : { siteId: init?.siteId ?? null, parentId: init?.parentId ?? null, code: '', name: '', type: init?.parentId ? 'Room' : 'Building', criticality: 'Medium', description: '', notesToTechnician: '', nameAr: '', notesToTechnicianAr: '', latitude: '', longitude: '', isActive: true, costCentreId: null, positionSource: null, positionAccuracyM: null });
    form.resetDirty();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [opened, location, init?.siteId, init?.parentId]);
  const siteId = form.values.siteId;
  // 0.42.0: how the position was set, and where the map dialog starts (the own point, else the one the place uses now).
  const own = form.values.latitude !== '' && form.values.longitude !== '' && isPosition(Number(form.values.latitude), Number(form.values.longitude));
  const here: LatLng | null = own ? { lat: Number(form.values.latitude), lng: Number(form.values.longitude) } : location?.position ? { lat: location.position.lat, lng: location.position.lng } : null;
  const untouched = samePair(form.values, location) && form.values.positionSource === (location?.positionSource ?? null);
  const positionText = own ? positionLine({ positionSource: form.values.positionSource, positionAccuracyM: form.values.positionAccuracyM, positionSetAt: untouched ? location?.positionSetAt : null }, t, fmtDate) : null;
  const rough = own ? roughNote(form.values, t) : null;
  /** Typing in a box is a typed position (no accuracy). */
  const typed = (field: 'latitude' | 'longitude', v: number | string) => form.setValues({ [field]: v, positionSource: 'Typed', positionAccuracyM: null } as Partial<LocationValues>);
  const parentOpts = useMemo(() => locationOptions(h?.locations ?? [], siteId, location?.id), [h, siteId, location?.id]);
  const submit = form.onSubmit(async (v) => {
    const body = locationBody(v, { maps, loaded: location, rowVersion: location?.rowVersion });
    try {
      const r = location ? await put<{ id: string }>(`/locations/${location.id}`, body) : await post<{ id: string }>('/locations', body);
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['hierarchy'] });
      await qc.invalidateQueries({ queryKey: ['location'] });
      onSaved?.(r.id);
      onClose();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened={opened} onClose={onClose} closeOnEscape={!picking} title={location ? t('locations.editLocation') : t('locations.newLocation')} size="lg">
      <form onSubmit={submit}>
        <Stack>
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <Select label={terms.site} required searchable data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))}
              {...form.getInputProps('siteId')} onChange={(v) => { form.setFieldValue('siteId', v); form.setFieldValue('parentId', null); }} />
            <Select data-help="loc.form.parent" label={t('locations.parent')} placeholder={t('locations.topLevel')} clearable searchable data={parentOpts} {...form.getInputProps('parentId')}
              comboboxProps={{ width: 'max-content', position: 'bottom-start' }} />
          </SimpleGrid>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput data-help="loc.form.code" label={t('common.code')} required {...form.getInputProps('code')} />
            <TextInput data-help="loc.form.name" label={t('common.name')} required style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} />
            <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={300} style={{ gridColumn: 'span 2' }} {...form.getInputProps('nameAr')} />
          </SimpleGrid>
          <SimpleGrid cols={2}>
            <Select data-help="loc.form.type" label={t('common.type')} required data={LOCATION_TYPES.map((x) => ({ value: x, label: t(`locationType.${x}`) }))} {...form.getInputProps('type')} />
            <Select label={t('criticality.label')} required data={listItems('criticality', t, form.values.criticality)} {...form.getInputProps('criticality')} />
          </SimpleGrid>
          <CostCentrePicker value={form.values.costCentreId} onChange={(v) => form.setFieldValue('costCentreId', v)} siteId={siteId}
            description={t('costCentres.locationHint')} error={form.errors.costCentreId} />
          <Textarea label={t('common.description')} autosize minRows={2} {...form.getInputProps('description')} />
          <Textarea label={t('locations.notesToTechnician')} description={t('locations.notesToTechnicianHint')} autosize minRows={2} {...form.getInputProps('notesToTechnician')} />
          <Textarea label={t('bilingual.notesAr')} dir="rtl" autosize minRows={2} {...form.getInputProps('notesToTechnicianAr')} />
          <SimpleGrid cols={2}>
            <NumberInput label={t('locations.latitude')} decimalScale={6} {...form.getInputProps('latitude')} onChange={(v) => typed('latitude', v)} />
            <NumberInput label={t('locations.longitude')} decimalScale={6} {...form.getInputProps('longitude')} onChange={(v) => typed('longitude', v)} />
          </SimpleGrid>
          {maps && <>
            {positionText && <Text fz="sm" c="dimmed">{positionText}</Text>}
            {rough && <Text fz="xs" c="dimmed">{rough}</Text>}
            <PositionButtons pickHelp={{ 'data-help': 'loc.form.pick-map' }} mineHelp={{ 'data-help': 'loc.form.my-position' }} gps start={here} onPicking={setPicking} siteId={siteId} hasPosition={form.values.latitude !== '' || form.values.longitude !== ''}
              onPicked={(p) => form.setValues({ latitude: p.lat, longitude: p.lng, positionSource: p.source, positionAccuracyM: p.accuracyM })}
              onClear={() => form.setValues({ latitude: '', longitude: '', positionSource: null, positionAccuracyM: null })} />
          </>}
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="loc.form.save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack>
      </form>
    </Modal>
  );
}
