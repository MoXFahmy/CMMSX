import { useMemo } from 'react';
import { Button, Group, Modal, NumberInput, Stack, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { post, put } from '@/api/client';
import { handleFormError, notifySuccess } from '@/components/utils';
import { useOrgTime } from '@/components/zoned';
import { defaultReturnHours, timeOutHours } from '@/lib/toolHours';
import { changeHoursRequest, hoursRequired, MAX_TOOL_NOTES, returnBody, type ToolBack } from '@/pages/work/tools';

/** The tool out that is being returned or marked lost: only what the dialog needs (a work order's out line or a row of the Tools page). */
export type ToolMoveLine = { checkoutId: string; unitNumber: string; outAt: string };
/** A return, a loss, or a change of the hours of a return that has come back. */
export type ToolMove = { kind: 'return' | 'lost'; line: ToolMoveLine } | { kind: 'change'; line: ToolBack };

/**
 * Return, mark lost, or change the hours of a return (0.41.0), for the work order's Tools tab, the Tools page and a unit's card. The hours start at the
 * server's own rule (quarter hours, 12 h for each calendar day in the organization's zone), so what is proposed is what the server would work out.
 */
export function ToolMoveDialog({ move, onClose, onDone }: { move: ToolMove; onClose: () => void; onDone: () => Promise<void> | void }) {
  const { t } = useTranslation();
  const { zone } = useOrgTime();
  const qc = useQueryClient();
  const line = move.line;
  const now = useMemo(() => new Date().toISOString(), []);
  const backAt = move.kind === 'change' ? move.line.returnedAt ?? now : now;
  const zoneName = zone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const max = timeOutHours(line.outAt, backAt);
  const start = move.kind === 'change' ? move.line.hours ?? 0 : defaultReturnHours(line.outAt, now, zoneName);
  const form = useForm({ initialValues: { hours: start as number | '', notes: '' } });
  const submit = form.onSubmit(async (v) => {
    // A change needs the hours (the server has no "no hours" for it): say so on the field.
    if (move.kind === 'change' && hoursRequired(v.hours)) { form.setFieldError('hours', t('common.required')); return; }
    try {
      if (move.kind === 'change') { const req = changeHoursRequest(move.line, Number(v.hours)); await put(req.url, req.body); }
      else await post(`/tools/checkouts/${line.checkoutId}/${move.kind === 'lost' ? 'lost' : 'return'}`, returnBody(v));
      notifySuccess(t(move.kind === 'change' ? 'qual.tools.changed' : move.kind === 'lost' ? 'qual.tools.markedLost' : 'qual.tools.returned'));
      await qc.invalidateQueries({ queryKey: ['tools'] }); // the Tools page and a unit's checkouts
      await onDone();
    } catch (e) { handleFormError(form, e); }
  });
  const title = move.kind === 'change' ? 'qual.tools.changeTitle' : move.kind === 'lost' ? 'qual.tools.lostTitle' : 'qual.tools.returnTitle';
  return (
    <Modal opened onClose={onClose} title={t(title, { unit: line.unitNumber })}>
      <form onSubmit={submit}><Stack gap="sm">
        {move.kind === 'lost' && <Text fz="sm" c="dimmed">{t('qual.tools.lostHint')}</Text>}
        <NumberInput label={t('qual.tools.hours')} description={t('qual.tools.hoursHint', { max })} min={0} max={max} step={0.25} decimalScale={2} {...form.getInputProps('hours')} />
        {move.kind !== 'change' && <TextInput label={t('qual.tools.notes')} maxLength={MAX_TOOL_NOTES} {...form.getInputProps('notes')} />}
        <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button type="submit" color={move.kind === 'lost' ? 'red' : undefined}>{t(move.kind === 'change' ? 'common.save' : move.kind === 'lost' ? 'qual.tools.lost' : 'qual.tools.return')}</Button></Group>
      </Stack></form>
    </Modal>
  );
}
