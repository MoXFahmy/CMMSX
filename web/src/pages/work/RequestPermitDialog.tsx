import { useState } from 'react';
import { Button, Group, Modal, Select, Stack, Text, TextInput, Textarea } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { PermitTypeRow, SupplierLookup, WorkOrderDetail } from '@/api/types';
import { pick } from '@/components/bilingual';
import { handleFormError, notifySuccess, notifyWarning } from '@/components/utils';
import { useForm } from '@mantine/form';
import { firstContractor } from './safetyTab';

type Values = { permitTypeId: string | null; description: string; holderCompanyId: string | null; holderName: string; holderPhone: string };

/**
 * Asks for a permit on a work order (0.40.0). The type is the requirement it was asked from, or any active type (which then becomes a requirement); the
 * holder is the work order's first contractor company until someone changes it. A request on running work holds it until the permit is issued (B2).
 */
export function RequestPermitDialog({ w, permitTypeId, onClose, onDone }: { w: Pick<WorkOrderDetail, 'id' | 'contractors'>; permitTypeId?: string; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const first = firstContractor(w);
  const form = useForm<Values>({ initialValues: { permitTypeId: permitTypeId ?? null, description: '', holderCompanyId: first?.companyId ?? null, holderName: first?.name ?? '', holderPhone: '' } });
  const { data: types } = useQuery({ queryKey: ['permit-types', 'active'], queryFn: () => get<PermitTypeRow[]>('/permit-types', { active: true }) });
  const { data: companies } = useQuery({ queryKey: ['suppliers', 'lookup', 'contractor'], queryFn: () => get<SupplierLookup[]>('/suppliers/lookup', { role: 'contractor' }) });
  const [busy, setBusy] = useState(false);
  const submit = form.onSubmit(async (v) => {
    setBusy(true);
    try {
      const r = await post<{ number: string; held?: boolean }>(`/work-orders/${w.id}/permits`, {
        permitTypeId: v.permitTypeId, description: v.description.trim() || null, holderCompanyId: v.holderCompanyId, holderName: v.holderName.trim() || null, holderPhone: v.holderPhone.trim() || null,
      });
      notifySuccess(t('safety.wo.requested', { number: r.number }));
      if (r.held) notifyWarning(t('safety.gate.addedHeld'));
      onClose();
      await onDone();
    } catch (e) { handleFormError(form, e); } finally { setBusy(false); }
  });
  const company = (companies ?? []).find((c) => c.id === form.values.holderCompanyId);
  return (
    <Modal opened onClose={onClose} title={t('safety.wo.requestPermit')} size="md">
      <form onSubmit={submit}>
        <Stack gap="sm">
          <Select label={t('safety.wo.permitType')} required searchable disabled={!!permitTypeId} nothingFoundMessage={t('common.noRecords')} error={form.errors.permitTypeId}
            data={(types ?? []).map((p) => ({ value: p.id, label: `${p.code} · ${pick(p.name, p.nameAr)}` }))} {...form.getInputProps('permitTypeId')} />
          <Textarea label={t('safety.wo.permitDescription')} autosize minRows={2} maxLength={1000} {...form.getInputProps('description')} />
          <Text fz="sm" fw={600}>{t('safety.wo.holder')}</Text>
          <Select label={t('safety.wo.holderCompany')} clearable searchable nothingFoundMessage={t('common.noRecords')} error={form.errors.holderCompanyId}
            data={(companies ?? []).map((c) => ({ value: c.id, label: c.name }))} value={form.values.holderCompanyId}
            onChange={(v) => { form.setFieldValue('holderCompanyId', v); const c = (companies ?? []).find((x) => x.id === v); if (c && !form.values.holderName.trim()) form.setFieldValue('holderName', c.name); }} />
          <TextInput label={t('safety.wo.holderName')} required maxLength={200} placeholder={company?.name} {...form.getInputProps('holderName')} />
          <TextInput label={t('safety.wo.holderPhone')} maxLength={50} {...form.getInputProps('holderPhone')} />
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
            <Button type="submit" loading={busy}>{t('safety.wo.requestPermit')}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
