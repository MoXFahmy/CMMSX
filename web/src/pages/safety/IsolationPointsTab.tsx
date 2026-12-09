import { useState } from 'react';
import { ActionIcon, Button, Card, Group, Modal, Select, Stack, Switch, Table, Text, TextInput, Textarea, Title } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconEdit, IconPlus, IconSparkles, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import { ENERGY_TYPES, LOCK_TYPES, VERIFY_METHODS, type IsolationPointRow } from '@/api/types';
import { ActiveChip } from '@/components/ActiveChip';
import { AssetPicker } from '@/components/AssetPicker';
import { useHierarchy, locationOptions } from '@/components/LocationPicker';
import { TranslateButton } from '@/components/TranslateButton';
import { pick } from '@/components/bilingual';
import { confirmDelete } from '@/components/confirm';
import { notifyError, notifySuccess } from '@/components/utils';
import { enumLabel } from './safety';
import { showSaveError } from './saveError';

type F = {
  siteId: string | null; assetId: string | null; locationId: string | null; code: string; where: string; whereAr: string;
  energyType: string; lockType: string; verifyMethod: string; verifyNotes: string; verifyNotesAr: string; isActive: boolean;
};
const blank: F = { siteId: null, assetId: null, locationId: null, code: '', where: '', whereAr: '', energyType: 'Electrical', lockType: 'Padlock', verifyMethod: 'TryStart', verifyNotes: '', verifyNotesAr: '', isActive: true };
const ar = (s: string) => (s.trim() ? s.trim() : null);

/**
 * An isolation point's editor (0.40.0): where it is, its energy, the lock that goes on it and how the lock is checked. It belongs to one site, and
 * its asset and place are on that site. <c>defaults</c> start a new point on a given site and asset, both fixed (the asset's Safety tab).
 */
export function IsolationPointEditor({ editing, defaults, assetLabel, onClose, onSaved }: {
  editing: IsolationPointRow | null; defaults?: { siteId: string; assetId: string | null }; assetLabel?: string; onClose: () => void; onSaved?: (p: IsolationPointRow) => void;
}) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: h } = useHierarchy();
  const form = useForm<F>({
    initialValues: editing
      ? { siteId: editing.siteId, assetId: editing.assetId, locationId: editing.locationId, code: editing.code, where: editing.where, whereAr: editing.whereAr ?? '', energyType: editing.energyType, lockType: editing.lockType,
        verifyMethod: editing.verifyMethod, verifyNotes: editing.verifyNotes ?? '', verifyNotesAr: editing.verifyNotesAr ?? '', isActive: editing.isActive }
      : { ...blank, siteId: defaults?.siteId ?? null, assetId: defaults?.assetId ?? null },
  });
  const refresh = () => qc.invalidateQueries({ queryKey: ['isolation-points'] });
  const submit = form.onSubmit(async (v) => {
    const body = { siteId: v.siteId, assetId: v.assetId, locationId: v.locationId, code: v.code, where: v.where, whereAr: ar(v.whereAr), energyType: v.energyType, lockType: v.lockType,
      verifyMethod: v.verifyMethod, verifyNotes: ar(v.verifyNotes), verifyNotesAr: ar(v.verifyNotesAr), fromAi: editing?.fromAi ?? false, isActive: v.isActive };
    try {
      const saved = editing ? await put<IsolationPointRow>(`/isolation-points/${editing.id}`, { ...body, rowVersion: editing.rowVersion }) : await post<IsolationPointRow>('/isolation-points', body);
      notifySuccess(t('common.saved')); await refresh(); onSaved?.(saved); onClose();
    } catch (e) { showSaveError(e, form.setErrors, () => { onClose(); return refresh(); }); }
  });
  const sites = (h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }));
  return (
    <Modal opened onClose={onClose} title={editing ? t('safety.points.edit') : t('safety.points.new')} size="lg">
      <form onSubmit={submit}><Stack>
        <Select data-help="settings.safety.point-site" label={t('safety.points.site')} required data={sites} disabled={!!defaults} searchable
          {...form.getInputProps('siteId')} onChange={(v) => { form.setFieldValue('siteId', v); form.setFieldValue('assetId', null); form.setFieldValue('locationId', null); }} />
        {defaults ? <Text fz="sm">{t('safety.points.asset')}: <b>{assetLabel ?? '—'}</b></Text>
          : <AssetPicker label={t('safety.points.asset')} value={form.values.assetId} onChange={(v) => form.setFieldValue('assetId', v)} siteId={form.values.siteId}
            initial={editing?.assetId ? { id: editing.assetId, assetNumber: '', name: editing.assetName ?? '' } : null} error={form.errors.assetId} />}
        <Select label={t('safety.points.location')} clearable searchable data={locationOptions(h?.locations ?? [], form.values.siteId)} {...form.getInputProps('locationId')} />
        <TextInput data-help="settings.safety.point-code" label={t('common.code')} required maxLength={30} {...form.getInputProps('code')} />
        <TextInput data-help="settings.safety.point-where" label={t('safety.points.where')} description={t('safety.points.whereHint')} required maxLength={300} {...form.getInputProps('where')} />
        <TextInput label={t('safety.points.whereAr')} dir="rtl" maxLength={300} {...form.getInputProps('whereAr')} />
        <Group grow align="flex-start">
          <Select data-help="settings.safety.point-energy" label={t('safety.points.energy')} allowDeselect={false} data={ENERGY_TYPES.map((x) => ({ value: x, label: enumLabel('energy', x, t) }))} {...form.getInputProps('energyType')} />
          <Select label={t('safety.points.lock')} allowDeselect={false} data={LOCK_TYPES.map((x) => ({ value: x, label: enumLabel('lock', x, t) }))} {...form.getInputProps('lockType')} />
          <Select label={t('safety.points.verify')} allowDeselect={false} data={VERIFY_METHODS.map((x) => ({ value: x, label: enumLabel('verify', x, t) }))} {...form.getInputProps('verifyMethod')} />
        </Group>
        <Textarea label={t('safety.points.verifyNotes')} autosize minRows={2} maxLength={500} {...form.getInputProps('verifyNotes')} />
        <Textarea label={t('safety.points.verifyNotesAr')} dir="rtl" autosize minRows={2} maxLength={500} {...form.getInputProps('verifyNotesAr')} />
        <Switch label={t('common.active')} description={t('safety.inactiveHint')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="settings.safety.point-save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}

/** Settings › Permits and safety › Isolation points (0.40.0): the points of the sites the person sees, filtered by site and asset. */
export function IsolationPointsTab({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: h } = useHierarchy();
  const [siteId, setSiteId] = useState<string | null>(null);
  const [assetId, setAssetId] = useState<string | null>(null);
  const [editing, setEditing] = useState<IsolationPointRow | 'new' | null>(null);
  const { data } = useQuery({ queryKey: ['isolation-points', siteId, assetId], queryFn: () => get<IsolationPointRow[]>('/isolation-points', { siteId, assetId }) });
  const rows = data ?? [];
  const refresh = () => qc.invalidateQueries({ queryKey: ['isolation-points'] });
  return (
    <Card>
      <Group justify="space-between" mb="xs" wrap="wrap">
        <div><Title order={5}>{t('safety.points.title')}</Title><Text fz="sm" c="dimmed">{t('safety.points.hint')}</Text></div>
        {editable && <Group gap="xs">
          <TranslateButton list="isolation-points" refresh={[['isolation-points']]} />
          <Button data-help="settings.safety.point-new" size="xs" leftSection={<IconPlus size={14} />} onClick={() => setEditing('new')}>{t('safety.points.new')}</Button>
        </Group>}
      </Group>
      <Group align="flex-end" mb="sm" wrap="wrap">
        <Select label={t('safety.points.site')} clearable searchable w={220} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId}
          onChange={(v) => { setSiteId(v); setAssetId(null); }} />
        <AssetPicker label={t('safety.points.asset')} value={assetId} onChange={setAssetId} siteId={siteId} />
      </Group>
      <Table.ScrollContainer minWidth={640}>
        <Table striped>
          <Table.Thead><Table.Tr>
            <Table.Th>{t('common.code')}</Table.Th><Table.Th>{t('safety.points.where')}</Table.Th><Table.Th>{t('safety.points.site')}</Table.Th><Table.Th>{t('safety.points.asset')}</Table.Th>
            <Table.Th>{t('safety.points.energy')}</Table.Th><Table.Th>{t('safety.points.lock')}</Table.Th><Table.Th />
          </Table.Tr></Table.Thead>
          <Table.Tbody>
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={7}><Text fz="sm" c="dimmed">{t('safety.points.none')}</Text></Table.Td></Table.Tr>}
            {rows.map((p) => (
              <Table.Tr key={p.id}>
                <Table.Td><Text fz="sm" fw={600}>{p.code}</Text></Table.Td>
                <Table.Td><Group gap={6}><Text fz="sm">{pick(p.where, p.whereAr)}</Text>{!p.isActive && <ActiveChip active={false} />}</Group></Table.Td>
                <Table.Td><Text fz="sm">{p.siteName ?? '—'}</Text></Table.Td>
                <Table.Td><Text fz="sm" c={p.assetName ? undefined : 'dimmed'}>{p.assetName ?? '—'}</Text></Table.Td>
                <Table.Td><Text fz="sm">{enumLabel('energy', p.energyType, t)}</Text></Table.Td>
                <Table.Td><Group gap={6}><Text fz="sm">{enumLabel('lock', p.lockType, t)}</Text>{p.fromAi && <IconSparkles size={14} aria-label={t('safety.aiSuggested')} />}</Group></Table.Td>
                <Table.Td>{editable && <Group gap={4} justify="flex-end" wrap="nowrap">
                  <ActionIcon variant="subtle" aria-label={t('common.edit')} onClick={() => setEditing(p)}><IconEdit size={16} /></ActionIcon>
                  <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => confirmDelete(`${p.code} · ${pick(p.where, p.whereAr)}`, async () => {
                    try { await del(`/isolation-points/${p.id}`); notifySuccess(t('common.saved')); await refresh(); } catch (e) { notifyError(e); await refresh(); } }, t('safety.points.deleteBody'))}><IconTrash size={16} /></ActionIcon>
                </Group>}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {editing && <IsolationPointEditor editing={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
    </Card>
  );
}
