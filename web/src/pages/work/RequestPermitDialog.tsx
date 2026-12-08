import { useState } from 'react';
import { Button, Group, Modal, Select, Stack, Text, TextInput, Textarea } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { PermitTypeRow, SupplierLookup, WorkOrderDetail } from '@/api/types';
import { confirmAction } from '@/components/confirm';
import { useEmployees } from '@/components/EmployeePicker';
import { handleFormError, notifySuccess, notifyWarning } from '@/components/utils';
import { useForm } from '@mantine/form';
import { addWarns, firstContractor, permitRequestBody, permitTypeOptions, type PermitRequestValues } from './safetyTab';
import { holderBlocked, holderMustBePicked } from './qualificationsPanel';

/**
 * Asks for a permit on a work order (0.40.0). The type is the requirement it was asked from (kept in the list when it has since been made inactive), or
 * any active type (which then becomes a requirement). The holder is an employee (their user may then suspend the permit, gets its notices and can't issue
 * or close it), a contractor company, or a name typed in; the work order's first contractor company is proposed until someone changes it. A request on
 * running work holds it until the permit is issued (B2): the person is warned first and told after.
 */
type Props = { w: Pick<WorkOrderDetail, 'id' | 'contractors' | 'siteId' | 'status'>; permitTypeId?: string; permitTypeLabel?: string; onClose: () => void; onDone: () => Promise<void> };

export function RequestPermitDialog(p: Props) {
  const { t } = useTranslation();
  return <Modal opened onClose={p.onClose} title={t('safety.wo.requestPermit')} size="md"><RequestPermitForm {...p} /></Modal>;
}

/**
 * The form inside the dialog (kept apart so it can be tested without the modal). A permit type that asks for qualifications (0.41.0) needs its holder
 * picked from the people or the contractor companies: a typed name alone is refused here with the reason, as it is by the server; a contractor's own
 * qualifications are not kept in CMX, which the note beside the company says.
 */
export function RequestPermitForm({ w, permitTypeId, permitTypeLabel, onClose, onDone }: Props) {
  const { t } = useTranslation();
  const first = firstContractor(w);
  const form = useForm<PermitRequestValues>({
    initialValues: { permitTypeId: permitTypeId ?? null, description: '', holderEmployeeId: null, holderCompanyId: first?.companyId ?? null, holderName: first?.name ?? '', holderPhone: '' },
  });
  const { data: types } = useQuery({ queryKey: ['permit-types', 'active'], queryFn: () => get<PermitTypeRow[]>('/permit-types', { active: true }) });
  const { data: companies } = useQuery({ queryKey: ['suppliers', 'lookup', 'contractor'], queryFn: () => get<SupplierLookup[]>('/suppliers/lookup', { role: 'contractor' }) });
  const { data: employees } = useEmployees(w.siteId);
  const [busy, setBusy] = useState(false);
  const send = async (v: PermitRequestValues) => {
    setBusy(true);
    try {
      const r = await post<{ number: string; held?: boolean }>(`/work-orders/${w.id}/permits`, permitRequestBody(v));
      notifySuccess(t('safety.wo.requested', { number: r.number }));
      if (r.held) notifyWarning(t('safety.gate.addedHeld'));
      onClose();
      await onDone();
    } catch (e) { handleFormError(form, e); } finally { setBusy(false); }
  };
  // B2: every request on running work holds it until the permit is issued; say so before it happens.
  const submit = form.onSubmit((v) => (addWarns(w, 'permitType') ? confirmAction(t('safety.gate.addWarn'), () => send(v)) : void send(v)));
  const company = (companies ?? []).find((c) => c.id === form.values.holderCompanyId);
  const chosenType = (types ?? []).find((x) => x.id === form.values.permitTypeId);
  const mustPick = holderMustBePicked(chosenType);
  const blocked = holderBlocked(chosenType, form.values);
  const pickEmployee = (id: string | null) => {
    form.setFieldValue('holderEmployeeId', id);
    const e = (employees ?? []).find((x) => x.id === id);
    // The name comes from the employee when none is typed (or it is still the proposed company's); the server fills a blank phone from the employee.
    if (e && (!form.values.holderName.trim() || form.values.holderName === company?.name)) form.setFieldValue('holderName', e.fullName);
  };
  return (
      <form onSubmit={submit}>
        <Stack gap="sm">
          <Select data-help="permit.request.type" label={t('safety.wo.permitType')} required searchable disabled={!!permitTypeId} nothingFoundMessage={t('common.noRecords')} error={form.errors.permitTypeId}
            data={permitTypeOptions(types ?? [], permitTypeId, permitTypeLabel)} {...form.getInputProps('permitTypeId')} />
          <Textarea data-help="permit.request.description" label={t('safety.wo.permitDescription')} autosize minRows={2} maxLength={1000} {...form.getInputProps('description')} />
          <Text fz="sm" fw={600}>{t('safety.wo.holder')}</Text>
          {/* A hint, not an alert: nothing has been tried yet (the Request button waits for a holder); the server's refusal shows on the person's field. */}
          {blocked && <Text fz="sm" c="dimmed">{t('qual.holder.choose')}</Text>}
          <Select data-help="permit.request.holder" label={t('safety.wo.holderEmployee')} description={t('safety.wo.holderEmployeeHint')} clearable searchable nothingFoundMessage={t('common.noRecords')}
            error={form.errors.holderEmployeeId} data={(employees ?? []).map((e) => ({ value: e.id, label: e.company ? `${e.fullName} (${e.company})` : e.fullName }))}
            value={form.values.holderEmployeeId} onChange={pickEmployee} />
          <Select label={t('safety.wo.holderCompany')} clearable searchable nothingFoundMessage={t('common.noRecords')} error={form.errors.holderCompanyId}
            data={(companies ?? []).map((c) => ({ value: c.id, label: c.name }))} value={form.values.holderCompanyId}
            onChange={(v) => { form.setFieldValue('holderCompanyId', v); const c = (companies ?? []).find((x) => x.id === v); if (c && !form.values.holderName.trim()) form.setFieldValue('holderName', c.name); }} />
          {mustPick && form.values.holderCompanyId && !form.values.holderEmployeeId && <Text fz="xs" c="dimmed">{t('qual.holder.contractorNote')}</Text>}
          <TextInput label={t('safety.wo.holderName')} required maxLength={200} placeholder={company?.name} {...form.getInputProps('holderName')} />
          <TextInput label={t('safety.wo.holderPhone')} maxLength={50} {...form.getInputProps('holderPhone')} />
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
            <Button data-help="permit.request.save" type="submit" loading={busy} disabled={blocked}>{t('safety.wo.requestPermit')}</Button>
          </Group>
        </Stack>
      </form>
  );
}
