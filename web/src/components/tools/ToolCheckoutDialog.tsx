import { useMemo } from 'react';
import { Button, Group, Modal, Select, Stack, Text, TextInput } from '@mantine/core';
import { DateTimePicker } from '@mantine/dates';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import { useEmployees } from '@/components/EmployeePicker';
import { useStores } from '@/components/PartPicker';
import { WorkOrderPicker } from '@/components/WorkOrderPicker';
import { handleFormError, notifySuccess } from '@/components/utils';
import { useOrgTime, zonedPickerToIso } from '@/components/zoned';
import { checkoutBody, hasHolder, MAX_TOOL_NOTES, unitOptions, type ToolUnitRow } from '@/pages/work/tools';

/**
 * Check a tool out (0.41.0), for a work order's Tools tab (the job is fixed and the tool is picked from the crib of the job's site) and for the Tools page
 * (the tool is fixed and the job is optional). Due back left empty is the end of today, the server's default.
 */
export function ToolCheckoutDialog({ unit, job, onClose, onDone }: {
  unit?: { id: string; label: string; storeId?: string | null } | null; job?: { id: string; siteId: string; assigneeId?: string | null } | null; onClose: () => void; onDone: () => Promise<void> | void;
}) {
  const { t } = useTranslation();
  const { zone } = useOrgTime();
  const qc = useQueryClient();
  const { data: units } = useQuery({ queryKey: ['tools', 'inCrib'], queryFn: () => get<ToolUnitRow[]>('/tools', { state: 'inCrib' }), enabled: !unit });
  const { data: people } = useEmployees(job?.siteId ?? null);
  const { data: stores } = useStores();
  // The server refuses a job at another site than the tool's, so with a job the only tools offered are those in that site's stores.
  const jobSiteId = job?.siteId;
  const siteStoreCodes = useMemo(() => (jobSiteId ? (stores ?? []).filter((x) => x.siteId === jobSiteId).map((x) => x.code) : undefined), [stores, jobSiteId]);
  const form = useForm({
    initialValues: { unitId: null as string | null, employeeId: (job?.assigneeId ?? null) as string | null, workOrderId: null as string | null, dueBackAt: null as string | null, notes: '' },
    // Opened from Tools (no unit given), the tool must be picked: the field says so rather than a request to a unit that isn't there.
    validate: { unitId: (v) => (!unit && !v ? t('qual.tools.needUnit') : null) },
  });
  // The job picker offers only jobs at the tool's site (the server refuses another site's job): the unit's store, or the store of the unit picked.
  const pickedStoreCode = (units ?? []).find((x) => x.unitId === form.values.unitId)?.storeCode;
  const toolSiteId = unit
    ? (stores ?? []).find((x) => x.id === unit.storeId)?.siteId
    : (stores ?? []).find((x) => x.code === pickedStoreCode)?.siteId;
  const submit = form.onSubmit(async (v) => {
    const unitId = unit?.id ?? v.unitId;
    if (!unitId) { form.setFieldError('unitId', t('qual.tools.needUnit')); return; }
    const workOrderId = job?.id ?? v.workOrderId;
    if (!hasHolder({ employeeId: v.employeeId, workOrderId })) { form.setFieldError('employeeId', t('qual.tools.needHolder')); return; }
    try {
      await post(`/tools/${unitId}/checkout`, checkoutBody({ employeeId: v.employeeId, workOrderId, dueBackAt: zonedPickerToIso(v.dueBackAt, zone), notes: v.notes }));
      notifySuccess(t('qual.tools.checkedOut'));
      await qc.invalidateQueries({ queryKey: ['tools'] });
      await onDone();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened onClose={onClose} title={unit ? t('qual.tools.checkoutUnitTitle', { unit: unit.label }) : t('qual.tools.checkout')}>
      <form onSubmit={submit}><Stack gap="sm">
        <Text fz="sm" c="dimmed">{t(unit ? 'qual.tools.checkoutHintUnit' : 'qual.tools.checkoutHint')}</Text>
        {!unit && <Select label={t('qual.tools.checkoutUnit')} required searchable data={unitOptions(units, siteStoreCodes)} nothingFoundMessage={t('common.noRecords')} {...form.getInputProps('unitId')} />}
        <Select data-help="inv.tools.to" label={t('qual.tools.checkoutPerson')} clearable searchable data={(people ?? []).map((e) => ({ value: e.id, label: e.fullName }))} {...form.getInputProps('employeeId')} />
        {!job && <WorkOrderPicker siteId={toolSiteId} label={t('qual.tools.checkoutJob')} value={form.values.workOrderId} onChange={(v) => form.setFieldValue('workOrderId', v)} />}
        <DateTimePicker data-help="inv.tools.due" label={t('qual.tools.dueBack')} description={t('qual.tools.dueBackHint')} clearable {...form.getInputProps('dueBackAt')} />
        <TextInput label={t('qual.tools.notes')} maxLength={MAX_TOOL_NOTES} {...form.getInputProps('notes')} />
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="inv.tools.save" type="submit">{t('qual.tools.checkout')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
