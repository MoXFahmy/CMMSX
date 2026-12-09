import { useEffect, useMemo, useState } from 'react';
import { Alert, Anchor, Button, Card, Group, Loader, Modal, MultiSelect, NumberInput, Select, SimpleGrid, Stack, Switch, Text, Textarea, TextInput, Tooltip } from '@mantine/core';
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconTrash } from '@tabler/icons-react';
import { ApiError, del, get, post, put } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import {
  FMEA_STRATEGIES, FREQ_UNITS, type FailureModeDetail, type FailureModeInput, type FailureModeTaskView, type FailureModeTaskInput, type FmeaHistoryView, type FmeaTemplateLink, type FrequencyUnit, type Lookup,
} from '@/api/types';
import { useCodeList } from '@/components/CodeSelect';
import { pick } from '@/components/bilingual';
import { confirmDelete } from '@/components/confirm';
import { notifyError, notifySuccess } from '@/components/utils';
import { DETECTION_HINTS, OCCURRENCE_HINTS, SEVERITY_HINTS, bandNameOf, blankInput, historyLine, ratingLabel, readyToFill, toInput } from './fmea';
import { AdoptDialog } from './AdoptDialog';
import { RpnChip } from './ModesTable';
import { TaskSteps } from './TaskSteps';
import { helpFirst } from '@/help/shell/anchor';

const MAX_TASKS = 5;
const MAX_CODES = 20;
const NO_INTERVAL = new Set(['RunToFailure', 'Redesign']);
const RATINGS = Array.from({ length: 10 }, (_, i) => i + 1);
const blankTask = (): FailureModeTaskInput => ({ id: null, description: '', descriptionAr: '', strategy: 'Inspect', frequency: null, unit: null, tradeId: null, estimatedHours: null, steps: [] });

/** What the save sends: blank texts out, an interval only where the strategy has one, blank steps dropped. */
export function toBody(f: FailureModeInput): FailureModeInput {
  return {
    ...f, name: f.name.trim(), nameAr: f.nameAr?.trim() || null, effect: f.effect?.trim() || null, causes: f.causes?.trim() || null, controls: f.controls?.trim() || null,
    tasks: (f.tasks ?? []).map((k) => {
      const hasInterval = !NO_INTERVAL.has(k.strategy) && typeof k.frequency === 'number' && k.frequency >= 1;
      return {
        ...k, description: k.description.trim(), descriptionAr: k.descriptionAr?.trim() || null,
        frequency: hasInterval ? k.frequency : null, unit: hasInterval ? k.unit ?? 'Month' : null,
        tradeId: k.tradeId || null, estimatedHours: typeof k.estimatedHours === 'number' ? k.estimatedHours : null,
        steps: (k.steps ?? []).filter((s) => s.description.trim()).map((s) => ({ description: s.description.trim(), descriptionAr: s.descriptionAr?.trim() || null, type: s.type, unit: s.type === 'Number' ? s.unit || null : null })),
      };
    }),
  };
}

/**
 * The failure mode editor (0.39.0): the texts, the S/O/D ratings with their scale hints, the 12-month history under Occurrence (with "Use N"),
 * the linked cause codes and the recommended tasks with their steps. Read-only without fmea.manage. A save sends the whole mode; a 409 (someone
 * else saved first) shows the server's message and reloads the mode.
 */
export function FailureModeEditor({ categoryId, categoryCode, modeId, readOnly, onClose }: { categoryId: string; categoryCode: string; modeId: string | null; readOnly: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const editable = !readOnly && can(P.fmeaManage);
  const canAdopt = editable && can(P.pmManage);
  const [adopting, setAdopting] = useState<FailureModeTaskView | null>(null);
  const detail = useQuery({ queryKey: ['fmea-mode', modeId], queryFn: () => get<FailureModeDetail>(`/failure-modes/${modeId}`), enabled: !!modeId, gcTime: 0 });
  const [form, setForm] = useState<FailureModeInput>(blankInput(categoryId));
  const [loaded, setLoaded] = useState(modeId === null);
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  // A saved mode fills the form once, when it first arrives (a reload after a 409 sets it again by hand).
  useEffect(() => {
    if (readyToFill(!!detail.data, detail.isFetching, loaded) && detail.data) { setForm(toInput(detail.data)); setLoaded(true); }
  }, [detail.data, detail.isFetching, loaded]);

  const setField = <K extends keyof FailureModeInput>(k: K, v: FailureModeInput[K]) => setForm((f) => ({ ...f, [k]: v }));
  const tasks = form.tasks ?? [];
  const setTask = (i: number, patch: Partial<FailureModeTaskInput>) => setField('tasks', tasks.map((k, n) => (n === i ? { ...k, ...patch } : k)));

  const history = useHistory(categoryId, form.failureCodeIds ?? [], detail.data?.history);
  const rpn = form.severity * form.occurrence * form.detection;

  const refresh = async () => {
    await Promise.all([qc.invalidateQueries({ queryKey: ['fmea-modes'] }), qc.invalidateQueries({ queryKey: ['fmea-categories'] }), qc.invalidateQueries({ queryKey: ['fmea-mode'] })]);
  };

  const save = async () => {
    const next: Record<string, string> = {};
    if (!form.name.trim()) next.name = t('fmea.nameRequired');
    if (tasks.some((k) => !k.description.trim())) next.tasks = t('fmea.taskRequired');
    setErrors(next);
    if (Object.keys(next).length > 0) return;
    setBusy(true);
    try {
      const body = toBody(form);
      if (modeId) await put(`/failure-modes/${modeId}`, body); else await post('/failure-modes', body);
      await refresh();
      notifySuccess(t('common.saved'));
      onClose();
    } catch (err) {
      if (err instanceof ApiError && err.status === 409) {
        // Someone else saved first: the server's words, then the mode as it is now.
        notifyError(err);
        const fresh = await detail.refetch();
        if (fresh.data) { setForm(toInput(fresh.data)); setErrors({}); }
        void qc.invalidateQueries({ queryKey: ['fmea-modes'] });
      } else if (err instanceof ApiError && Object.keys(err.fieldErrors).length > 0) setErrors(err.fieldErrors);
      else notifyError(err);
    } finally { setBusy(false); }
  };

  const remove = () => confirmDelete(pick(form.name, form.nameAr), async () => {
    try {
      await del(`/failure-modes/${modeId}`);
      await refresh();
      notifySuccess(t('fmea.deleted'));
      onClose();
    } catch (err) { notifyError(err); }
  }, t('fmea.deleteBody'));

  const otherErrors = Object.entries(errors).filter(([k]) => k !== 'name' && k !== 'tasks');
  return (
    <Modal opened onClose={onClose} size="xl" title={modeId ? t('fmea.editMode') : t('fmea.newMode')} closeOnClickOutside={false}>
      {modeId && detail.isLoading && <Loader size="sm" />}
      {modeId && detail.isError && <Text c="red">{t('fmea.loadFailed')}</Text>}
      {loaded && (
        <Stack gap="md">
          {!editable && <Alert color="gray" variant="light">{t('fmea.readOnly')}</Alert>}
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <TextInput data-help="fmea.mode.name" label={t('fmea.name')} required maxLength={200} readOnly={!editable} value={form.name} error={errors.name} onChange={(e) => setField('name', e.currentTarget.value)} />
            <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={200} readOnly={!editable} value={form.nameAr ?? ''} onChange={(e) => setField('nameAr', e.currentTarget.value)} />
          </SimpleGrid>
          <Textarea data-help="fmea.mode.effect" label={t('fmea.effect')} autosize minRows={2} maxLength={1000} readOnly={!editable} value={form.effect ?? ''} onChange={(e) => setField('effect', e.currentTarget.value)} />
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <Textarea data-help="fmea.mode.causes" label={t('fmea.causes')} autosize minRows={2} maxLength={1000} readOnly={!editable} value={form.causes ?? ''} onChange={(e) => setField('causes', e.currentTarget.value)} />
            <Textarea label={t('fmea.controls')} autosize minRows={2} maxLength={1000} readOnly={!editable} value={form.controls ?? ''} onChange={(e) => setField('controls', e.currentTarget.value)} />
          </SimpleGrid>

          <Card withBorder padding="sm">
            <Stack gap="sm">
              <Group justify="space-between" wrap="wrap">
                <Text fw={600}>{t('fmea.rpn')}</Text>
                <RpnChip rpn={rpn} band={bandNameOf(rpn)} />
              </Group>
              <SimpleGrid cols={{ base: 1, sm: 3 }}>
                <RatingSelect helpProps={{ 'data-help': 'fmea.mode.severity' }} label={t('fmea.severityLabel')} hints={SEVERITY_HINTS} value={form.severity} disabled={!editable} onChange={(v) => setField('severity', v)} />
                <Stack gap={4}>
                  <RatingSelect helpProps={{ 'data-help': 'fmea.mode.occurrence' }} label={t('fmea.occurrenceLabel')} hints={OCCURRENCE_HINTS} value={form.occurrence} disabled={!editable} onChange={(v) => setField('occurrence', v)} />
                  {history && (
                    <Group gap={6} wrap="wrap">
                      <Text fz="xs" c="dimmed" style={{ flex: '1 1 160px' }}>{historyLine(history, t, (form.failureCodeIds ?? []).length)}</Text>
                      {editable && history.suggestedOccurrence !== null && history.suggestedOccurrence !== form.occurrence && (
                        <Button size="compact-xs" variant="light" onClick={() => setField('occurrence', history.suggestedOccurrence!)}>{t('fmea.use', { n: history.suggestedOccurrence })}</Button>
                      )}
                    </Group>
                  )}
                </Stack>
                <RatingSelect helpProps={{ 'data-help': 'fmea.mode.detection' }} label={t('fmea.detectionLabel')} hints={DETECTION_HINTS} value={form.detection} disabled={!editable} onChange={(v) => setField('detection', v)} />
              </SimpleGrid>
            </Stack>
          </Card>

          <CauseCodes value={form.failureCodeIds ?? []} saved={detail.data} editable={editable} onChange={(ids) => setField('failureCodeIds', ids)} />

          <Stack gap="xs">
            <Group justify="space-between">
              <div>
                <Text fw={600}>{t('fmea.tasks')} ({tasks.length})</Text>
                <Text fz="xs" c="dimmed">{t('fmea.tasksHint')}</Text>
              </div>
              {editable && tasks.length < MAX_TASKS && <Button data-help="fmea.mode.add-task" size="xs" variant="light" leftSection={<IconPlus size={14} />} onClick={() => setField('tasks', [...tasks, blankTask()])}>{t('fmea.addTask')}</Button>}
            </Group>
            {errors.tasks && <Text c="red" fz="sm">{errors.tasks}</Text>}
            {(() => { let adoptable = 0; return tasks.map((k, i) => (
              <TaskCard key={k.id ?? `new-${i}`} index={canAdopt && k.id && modeId ? adoptable++ : 1} task={k} editable={editable} template={detail.data?.tasks.find((x) => x.id === k.id)?.template ?? null}
                onAdopt={canAdopt && k.id && modeId ? () => { const saved = detail.data?.tasks.find((x) => x.id === k.id); if (saved) setAdopting(saved); } : undefined}
                onChange={(patch) => setTask(i, patch)} onRemove={() => setField('tasks', tasks.filter((_, n) => n !== i))} />
            )); })()}
          </Stack>

          {otherErrors.length > 0 && <Alert color="red" variant="light">{otherErrors.map(([, m]) => m).join(' ')}</Alert>}
          <Group justify="space-between" mt="xs">
            <div>{editable && modeId && <Button color="red" variant="subtle" leftSection={<IconTrash size={14} />} onClick={remove}>{t('common.delete')}</Button>}</div>
            <Group gap="sm">
              {editable && <Switch label={t('common.active')} checked={form.isActive ?? true} onChange={(e) => setField('isActive', e.currentTarget.checked)} />}
              <Button variant="default" onClick={onClose}>{editable ? t('common.cancel') : t('common.close')}</Button>
              {editable && <Button data-help="fmea.mode.save" loading={busy} onClick={() => void save()}>{t('common.save')}</Button>}
            </Group>
          </Group>
        </Stack>
      )}
      {adopting && modeId && detail.data && (
        <AdoptDialog modeId={modeId} categoryCode={categoryCode} modeSequence={detail.data.sequence} task={adopting} onClose={() => setAdopting(null)} onDone={() => void refresh()} />
      )}
    </Modal>
  );
}

/** The history line's numbers follow the cause codes being chosen: the server counts them. Before the first answer, the saved mode's own numbers. */
function useHistory(categoryId: string, codeIds: string[], saved: FmeaHistoryView | undefined) {
  const key = [...codeIds].sort().join(',');
  const { data } = useQuery({
    queryKey: ['fmea-history', categoryId, key],
    queryFn: () => get<FmeaHistoryView>('/failure-modes/history', { categoryId, codeIds: codeIds }),
    placeholderData: keepPreviousData,
  });
  return data ?? saved;
}

function RatingSelect({ label, hints, value, disabled, onChange, helpProps }: { helpProps?: { 'data-help'?: string }; label: string; hints: string[]; value: number; disabled: boolean; onChange: (v: number) => void }) {
  const { t } = useTranslation();
  return (
    <Select {...helpProps} label={label} allowDeselect={false} disabled={disabled} value={String(value)} onChange={(v) => v && onChange(Number(v))}
      data={RATINGS.map((n) => ({ value: String(n), label: ratingLabel(hints, n, t) }))} comboboxProps={{ width: 'max-content', position: 'bottom-start' }} />
  );
}

/** The cause codes a mode is linked to: active, non-catch-all codes to add, and the codes already linked kept (greyed when inactive). */
function CauseCodes({ value, saved, editable, onChange }: { value: string[]; saved: FailureModeDetail | undefined; editable: boolean; onChange: (ids: string[]) => void }) {
  const { t } = useTranslation();
  const { data: list } = useCodeList('/failure-codes');
  const data = useMemo(() => {
    const options = (list ?? []).filter((c) => c.isActive && !c.isCatchAll).map((c) => ({ value: c.id, label: `${c.code} · ${pick(c.name, c.nameAr)}`, disabled: false }));
    const known = new Set(options.map((o) => o.value));
    // A code linked when the mode loaded stays in the list even if it has been made inactive, made a catch-all or deleted: greyed, and not offered again once removed.
    const kept = (saved?.codes ?? []).filter((c) => !known.has(c.id)).map((c) => ({ value: c.id, label: `${c.code} · ${c.name} (${t('fmea.inactiveSuffix')})`, disabled: true }));
    return [...kept, ...options];
  }, [list, saved, t]);
  return (
    <MultiSelect label={t('fmea.codes')} description={t('fmea.codesHint')} placeholder={t('fmea.codesPlaceholder')} searchable clearable={editable} readOnly={!editable} data={data} value={value}
      maxValues={MAX_CODES} nothingFoundMessage={t('common.noRecords')} onChange={onChange}
      renderOption={({ option }) => <Text fz="sm" c={(option as { disabled?: boolean }).disabled ? 'dimmed' : undefined}>{option.label}</Text>} />
  );
}

/** One recommended task: text, strategy, interval, trade, hours, steps and the work template it became. */
function TaskCard({ task, editable, template, onAdopt, onChange, onRemove, index }: {
  index: number;
  task: FailureModeTaskInput; editable: boolean; template: FmeaTemplateLink | null; onAdopt?: () => void; onChange: (patch: Partial<FailureModeTaskInput>) => void; onRemove: () => void;
}) {
  const { t } = useTranslation();
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const noInterval = NO_INTERVAL.has(task.strategy);
  return (
    <Card withBorder padding="sm">
      <Stack gap="xs">
        <Group align="flex-start" wrap="nowrap">
          <SimpleGrid cols={{ base: 1, sm: 2 }} style={{ flex: 1 }}>
            <TextInput label={t('fmea.taskText')} required maxLength={500} readOnly={!editable} value={task.description} onChange={(e) => onChange({ description: e.currentTarget.value })} />
            <TextInput label={t('bilingual.descriptionAr')} dir="rtl" maxLength={500} readOnly={!editable} value={task.descriptionAr ?? ''} onChange={(e) => onChange({ descriptionAr: e.currentTarget.value })} />
          </SimpleGrid>
          {editable && <Button color="red" variant="subtle" size="compact-sm" mt={24} aria-label={t('fmea.removeTask')} onClick={onRemove}><IconTrash size={14} /></Button>}
        </Group>
        <Group gap="sm" align="flex-end" wrap="wrap">
          <Select w={180} label={t('fmea.strategy')} allowDeselect={false} disabled={!editable} value={task.strategy}
            data={FMEA_STRATEGIES.map((s) => ({ value: s, label: t(`fmea.strategies.${s}`) }))}
            onChange={(v) => v && onChange({ strategy: v as FailureModeTaskInput['strategy'], ...(NO_INTERVAL.has(v) ? { frequency: null, unit: null } : {}) })} />
          {noInterval ? <Text fz="sm" c="dimmed" pb={8}>{t('fmea.noInterval')}</Text> : (
            <>
              <NumberInput w={110} label={t('fmea.every')} min={1} max={1000} allowDecimal={false} allowNegative={false} readOnly={!editable} value={task.frequency ?? ''}
                onChange={(v) => onChange({ frequency: typeof v === 'number' ? v : null, unit: typeof v === 'number' ? task.unit ?? 'Month' : null })} />
              <Select w={130} label={t('pm.unit')} allowDeselect={false} disabled={!editable || task.frequency == null} value={task.unit ?? 'Month'}
                data={FREQ_UNITS.map((u) => ({ value: u, label: t(`pm.units.${u}`) }))} onChange={(v) => v && onChange({ unit: v as FrequencyUnit })} />
            </>
          )}
          <Select w={180} label={t('fmea.trade')} clearable searchable disabled={!editable} value={task.tradeId ?? null} data={(trades ?? []).filter((x) => x.isActive || x.id === task.tradeId).map((x) => ({ value: x.id, label: x.name }))}
            onChange={(v) => onChange({ tradeId: v })} />
          <NumberInput w={130} label={t('fmea.hours')} min={0} decimalScale={2} allowNegative={false} readOnly={!editable} value={task.estimatedHours ?? ''}
            onChange={(v) => onChange({ estimatedHours: typeof v === 'number' ? v : null })} />
        </Group>
        <TaskSteps value={task.steps ?? []} editable={editable} onChange={(steps) => onChange({ steps })} />
        {task.id && (
          <Group justify="space-between" wrap="wrap" gap="xs">
            <Text fz="sm">{t('fmea.template')}: {template
              ? <Anchor component={Link} to={`/pm/templates/${template.id}`}>{template.code} · {template.name}</Anchor>
              : <Text component="span" c="dimmed">{t('fmea.noTemplate')}</Text>}</Text>
            {onAdopt && <Tooltip label={t('fmea.adopt.savedHint')} withArrow><Button {...helpFirst(index, 'fmea.mode.adopt')} size="compact-sm" variant="light" onClick={onAdopt}>{t('fmea.adopt.button')}</Button></Tooltip>}
          </Group>
        )}
      </Stack>
    </Card>
  );
}
