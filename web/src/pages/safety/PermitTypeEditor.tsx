import { ActionIcon, Button, Checkbox, Divider, Group, Modal, NumberInput, Stack, Switch, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconTrash } from '@tabler/icons-react';
import { post, put } from '@/api/client';
import type { GasReading, PermitQuestion, PermitRole, PermitTypeRow } from '@/api/types';
import { notifySuccess } from '@/components/utils';
import { QualificationSelect, useQualifications } from '@/components/QualificationSelect';
import { showSaveError } from './saveError';

/** The limits the server keeps (0.40.0). */
export const MAX_GAS_READINGS = 6, MAX_QUESTIONS = 20, MAX_EXTRA_SIGNATURES = 5;

type F = {
  code: string; name: string; nameAr: string; needsApproval: boolean; maxValidityHours: number | ''; gasTestRequired: boolean;
  gasReadings: { name: string; nameAr: string; unit: string; min: number | ''; max: number | '' }[];
  questions: { text: string; textAr: string }[]; extraSignatures: { name: string; nameAr: string }[]; isActive: boolean;
  /** 0.41.0: the qualifications this permit type asks for. */
  qualificationIds?: string[];
};
const blank: F = { code: '', name: '', nameAr: '', needsApproval: true, maxValidityHours: 8, gasTestRequired: false, gasReadings: [], questions: [], extraSignatures: [], isActive: true, qualificationIds: [] };
const orBlank = (n: number | null) => (n === null ? '' : n);
const orNull = (n: number | '') => (n === '' ? null : n);

const fromRow = (r: PermitTypeRow): F => ({
  code: r.code, name: r.name, nameAr: r.nameAr ?? '', needsApproval: r.needsApproval, maxValidityHours: r.maxValidityHours, gasTestRequired: r.gasTestRequired,
  gasReadings: r.gasReadings.map((g) => ({ name: g.name, nameAr: g.nameAr ?? '', unit: g.unit, min: orBlank(g.min), max: orBlank(g.max) })),
  questions: r.questions.map((q) => ({ text: q.text, textAr: q.textAr ?? '' })), extraSignatures: r.extraSignatures.map((s) => ({ name: s.name, nameAr: s.nameAr ?? '' })), isActive: r.isActive,
  qualificationIds: r.qualificationIds ?? [],
});

/**
 * The request body: blank limits are no limit, blank Arabic is none. The qualifications go only when asked for (<c>withQualifications</c>: the
 * catalogue could be read); left out, the server keeps the permit type's own.
 */
export function permitTypeBody(v: F, rowVersion?: string, sequence?: number, withQualifications = false) {
  const ar = (s: string) => (s.trim() ? s.trim() : null);
  return {
    code: v.code, name: v.name, nameAr: ar(v.nameAr), needsApproval: v.needsApproval, maxValidityHours: v.maxValidityHours === '' ? 0 : v.maxValidityHours, gasTestRequired: v.gasTestRequired,
    gasReadings: v.gasReadings.map((g): GasReading => ({ name: g.name, nameAr: ar(g.nameAr), unit: g.unit.trim(), min: orNull(g.min), max: orNull(g.max) })),
    questions: v.questions.map((q): PermitQuestion => ({ text: q.text, textAr: ar(q.textAr) })),
    extraSignatures: v.extraSignatures.map((s): PermitRole => ({ name: s.name, nameAr: ar(s.nameAr) })), isActive: v.isActive, sequence: sequence ?? 0, rowVersion,
    ...(withQualifications ? { qualificationIds: v.qualificationIds ?? [] } : {}),
  };
}

/** A permit type's editor (0.40.0), shown while it is rendered (the list mounts it per open): when it needs approval, how long a permit lasts at most, its gas readings with their limits, the questions asked at each issue and the extra signatures. */
export function PermitTypeEditor({ editing, onClose }: { editing: PermitTypeRow | null; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const form = useForm<F>({ initialValues: editing ? fromRow(editing) : blank });
  const quals = useQualifications();
  const refresh = () => qc.invalidateQueries({ queryKey: ['permit-types'] });
  const submit = form.onSubmit(async (v) => {
    try {
      if (editing) await put(`/permit-types/${editing.id}`, permitTypeBody(v, editing.rowVersion, editing.sequence, !!quals.data)); else await post('/permit-types', permitTypeBody(v, undefined, undefined, !!quals.data));
      notifySuccess(t('common.saved')); await refresh(); onClose();
    } catch (e) { showSaveError(e, form.setErrors, () => { onClose(); return refresh(); }); }
  });
  const v = form.values;
  return (
    <Modal opened onClose={onClose} title={editing ? t('safety.types.edit') : t('safety.types.new')} size="xl">
      <form onSubmit={submit}><Stack>
        <Group grow align="flex-start">
          <TextInput label={t('common.code')} required maxLength={20} {...form.getInputProps('code')} />
          <TextInput label={t('common.name')} required maxLength={100} {...form.getInputProps('name')} />
          <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={100} {...form.getInputProps('nameAr')} />
        </Group>
        <Group align="flex-start">
          <NumberInput label={t('safety.types.maxValidity')} description={t('safety.types.maxValidityHint')} min={1} max={168} allowDecimal={false} w={220} required {...form.getInputProps('maxValidityHours')} />
          <Stack gap="xs" mt={4}>
            <Switch label={t('safety.types.needsApproval')} description={t('safety.types.needsApprovalHint')} {...form.getInputProps('needsApproval', { type: 'checkbox' })} />
            <Switch label={t('common.active')} description={t('safety.inactiveHint')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          </Stack>
        </Group>

        <QualificationSelect label={t('qual.permit.required')} description={t('qual.permit.requiredHint')} value={v.qualificationIds ?? []}
          onChange={(ids) => form.setFieldValue('qualificationIds', ids)} error={form.errors.qualificationIds} />

        <Divider label={t('safety.types.gasTest')} labelPosition="left" />
        <Checkbox label={t('safety.types.gasTestRequired')} description={t('safety.types.gasTestHint')} {...form.getInputProps('gasTestRequired', { type: 'checkbox' })} />
        {v.gasReadings.map((_g, i) => (
          <Group key={i} gap={6} align="flex-end" wrap="wrap">
            <TextInput size="xs" style={{ flex: '2 1 120px' }} label={i === 0 ? t('safety.types.readingName') : undefined} aria-label={t('safety.types.readingName')} maxLength={40} {...form.getInputProps(`gasReadings.${i}.name`)} />
            <TextInput size="xs" style={{ flex: '2 1 120px' }} dir="rtl" label={i === 0 ? t('bilingual.nameAr') : undefined} aria-label={t('bilingual.nameAr')} maxLength={40} {...form.getInputProps(`gasReadings.${i}.nameAr`)} />
            <TextInput size="xs" w={80} label={i === 0 ? t('safety.types.unit') : undefined} aria-label={t('safety.types.unit')} maxLength={10} {...form.getInputProps(`gasReadings.${i}.unit`)} />
            <NumberInput size="xs" w={100} label={i === 0 ? t('safety.types.min') : undefined} aria-label={t('safety.types.min')} decimalScale={3} {...form.getInputProps(`gasReadings.${i}.min`)} />
            <NumberInput size="xs" w={100} label={i === 0 ? t('safety.types.max') : undefined} aria-label={t('safety.types.max')} decimalScale={3} {...form.getInputProps(`gasReadings.${i}.max`)} />
            <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => form.removeListItem('gasReadings', i)}><IconTrash size={14} /></ActionIcon>
          </Group>
        ))}
        <Text fz="xs" c="dimmed">{t('safety.types.limitsHint')}</Text>
        {v.gasReadings.length < MAX_GAS_READINGS && (
          <div><Button size="xs" variant="light" leftSection={<IconPlus size={14} />}
            onClick={() => form.insertListItem('gasReadings', { name: '', nameAr: '', unit: '', min: '', max: '' })}>{t('safety.types.addReading')}</Button></div>
        )}

        <Divider label={t('safety.types.questions')} labelPosition="left" />
        <Text fz="xs" c="dimmed">{t('safety.types.questionsHint')}</Text>
        {v.questions.map((_q, i) => (
          <Group key={i} gap={6} align="flex-end" wrap="nowrap">
            <TextInput size="xs" style={{ flex: 1 }} aria-label={t('safety.types.question')} maxLength={300} {...form.getInputProps(`questions.${i}.text`)} />
            <TextInput size="xs" style={{ flex: 1 }} dir="rtl" aria-label={t('safety.types.questionAr')} placeholder={t('safety.types.questionAr')} maxLength={300} {...form.getInputProps(`questions.${i}.textAr`)} />
            <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => form.removeListItem('questions', i)}><IconTrash size={14} /></ActionIcon>
          </Group>
        ))}
        {v.questions.length < MAX_QUESTIONS && (
          <div><Button size="xs" variant="light" leftSection={<IconPlus size={14} />} onClick={() => form.insertListItem('questions', { text: '', textAr: '' })}>{t('safety.types.addQuestion')}</Button></div>
        )}

        <Divider label={t('safety.types.extraSignatures')} labelPosition="left" />
        <Text fz="xs" c="dimmed">{t('safety.types.extraSignaturesHint')}</Text>
        {v.extraSignatures.map((_s, i) => (
          <Group key={i} gap={6} align="flex-end" wrap="nowrap">
            <TextInput size="xs" style={{ flex: 1 }} aria-label={t('safety.types.role')} maxLength={60} {...form.getInputProps(`extraSignatures.${i}.name`)} />
            <TextInput size="xs" style={{ flex: 1 }} dir="rtl" aria-label={t('safety.types.roleAr')} placeholder={t('safety.types.roleAr')} maxLength={60} {...form.getInputProps(`extraSignatures.${i}.nameAr`)} />
            <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => form.removeListItem('extraSignatures', i)}><IconTrash size={14} /></ActionIcon>
          </Group>
        ))}
        {v.extraSignatures.length < MAX_EXTRA_SIGNATURES && (
          <div><Button size="xs" variant="light" leftSection={<IconPlus size={14} />} onClick={() => form.insertListItem('extraSignatures', { name: '', nameAr: '' })}>{t('safety.types.addRole')}</Button></div>
        )}

        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="settings.safety.type-save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
