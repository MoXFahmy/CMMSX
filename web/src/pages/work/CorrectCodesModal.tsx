import { useEffect } from 'react';
import { Button, Group, Modal, Stack, Text } from '@mantine/core';
import { useForm } from '@mantine/form';
import { IconCheck } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { put } from '@/api/client';
import type { WorkOrderDetail } from '@/api/types';
import { SuggestedCodeFields, useCodeHistory, type CodeValues } from '@/components/CodeSuggestions';
import { LastJobsStrip } from '@/components/LastJobsStrip';
import { handleFormError, notifySuccess } from '@/components/utils';

const valuesOf = (w: WorkOrderDetail): CodeValues => ({ symptomId: w.symptomId ?? null, failureCodeId: w.failureCodeId ?? null, remedyId: w.remedyId ?? null });

/**
 * A supervisor corrects the symptom, cause and remedy of completed or closed work without reopening it (0.31.0). Only the three
 * codes change (PUT /work-orders/{id}/codes, a full replacement); status, dates, costs and notes stay as they were. Flagged
 * work becomes "Corrected"; correcting unflagged work is recorded as a supervisor's correction.
 */
export function CorrectCodesModal({ w, opened, onClose, onDone }: { w: WorkOrderDetail; opened: boolean; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const form = useForm<CodeValues>({ initialValues: valuesOf(w) });
  const { data: history } = useCodeHistory(w.id, opened);
  useEffect(() => { if (opened) { form.setValues(valuesOf(w)); form.clearErrors(); } /* eslint-disable-next-line react-hooks/exhaustive-deps */ }, [opened]);
  const submit = form.onSubmit(async (v) => {
    try {
      await put(`/work-orders/${w.id}/codes`, { symptomId: v.symptomId, causeId: v.failureCodeId, remedyId: v.remedyId });
      notifySuccess(t('codeCheck.corrected')); onClose(); await onDone();
    } catch (e) { handleFormError(form, e); } // field errors come back as symptomId, failureCodeId and remedyId
  });
  return (
    <Modal opened={opened} onClose={onClose} title={t('codeCheck.correctTitle', { number: w.number })} size="lg">
      <form onSubmit={submit}><Stack>
        <Text fz="sm" c="dimmed">{t('codeCheck.correctHint')}</Text>
        <LastJobsStrip jobs={history?.lastJobs ?? []} asset={w.asset?.assetNumber} newTab />
        <SuggestedCodeFields history={history} values={form.values} onChange={(field, value) => form.setFieldValue(field, value)}
          current={{ symptom: w.symptom, failureCode: w.failureCode, remedy: w.remedy }}
          errors={{ symptomId: form.errors.symptomId, failureCodeId: form.errors.failureCodeId, remedyId: form.errors.remedyId }} />
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button type="submit" leftSection={<IconCheck size={16} />} loading={form.submitting}>{t('common.save')}</Button>
        </Group>
      </Stack></form>
    </Modal>
  );
}
