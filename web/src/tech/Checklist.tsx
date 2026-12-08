import { useRef, useState } from 'react';
import { ActionIcon, Badge, Button, Card, Checkbox, Group, NumberInput, Select, Stack, Text, TextInput } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { IconCamera, IconCheck, IconChecks, IconLock, IconShieldCheck } from '@tabler/icons-react';
import { AnswerButtons } from '@/components/AnswerButtons';
import { answered, failed, levelColor, outOfRange, rangeMessage, roundProgress, tooBig } from '@/components/measure';
import { notifyError } from '@/components/utils';
import { safetyOpen } from './complete';
import { normalRange } from './jobLayout';
import type { TechBundle, TechJob, TechPlaces, TechStep } from './types';
import { StatusChip } from '@/components/StatusChip';
import { toneOfColor } from '@/components/tones';
import { helpFirst } from '@/help/shell/anchor';

type Payload = { isDone?: boolean; answer?: string; value?: number; text?: string; meterId?: string; reading?: string; remarks?: string };

/** What answered() needs from a phone step (a step from an older server has no type: a Check step whose tick is its answer). */
const state = (s: TechStep) => ({
  type: s.type ?? 'Check', answer: s.answer ?? ((s.type ?? 'Check') === 'Check' && s.isDone ? 'Ok' as const : null), value: s.value, textValue: s.textValue, level: s.level,
});

/**
 * The job's checklist on the phone (0.13.0), offline: an answer that fits each step, safety steps first, All OK, a photo on a step, the level of a
 * reading as it is typed, and the follow-up the server raised (after a refresh).
 */
export function Checklist({ job, bundle, meters, stepPhotos, onChange, onPhoto }: {
  job: TechJob; bundle?: TechBundle; meters: TechPlaces['meters']; stepPhotos: Record<string, number>; onChange: (taskId: string, p: Payload) => void; onPhoto: (taskId: string, file: File) => void;
}) {
  const { t } = useTranslation();
  const groups = job.roundAssets.length > 0
    ? job.roundAssets.map((a) => ({ key: a.id, assetId: a.id as string | null, title: `${a.assetNumber} · ${a.name}` as string | null, tasks: job.tasks.filter((x) => x.assetId === a.id) }))
      .concat([{ key: 'other', assetId: null, title: null, tasks: job.tasks.filter((x) => !job.roundAssets.some((a) => a.id === x.assetId)) }]).filter((g) => g.tasks.length > 0)
    : [{ key: 'all', assetId: null as string | null, title: null as string | null, tasks: job.tasks }];
  const allOk = (list: TechStep[]) => list.filter((s) => (s.type ?? 'Check') === 'Check' && !s.beforeStart && !s.photoRequired && !answered(state(s)))
    .forEach((s) => onChange(s.id, { answer: 'Ok' }));
  const done = job.tasks.filter((s) => answered(state(s))).length;
  const sorted = (list: TechStep[]) => [...list].sort((a, b) => Number(!!b.beforeStart) - Number(!!a.beforeStart) || a.sequence - b.sequence);
  // Steps are numbered in the order they show, across the round's assets.
  const shown = groups.flatMap((g) => sorted(g.tasks));
  const numbers = new Map(shown.map((s, i) => [s.id, i + 1]));
  // Help anchors sit on the first step of each kind that shows, so each is the index among steps of that kind (not the overall index).
  const kindOf = (pick: (s: TechStep) => boolean) => new Map(shown.filter(pick).map((s, i) => [s.id, i]));
  const kinds = {
    ok: kindOf((s) => (s.type ?? 'Check') === 'Check' && !s.beforeStart),
    safety: kindOf((s) => (s.type ?? 'Check') === 'Check' && !!s.beforeStart),
    reading: kindOf((s) => s.type === 'Number' || s.type === 'Meter'),
    photo: kindOf((s) => !!s.photoRequired),
  };
  return (
    <Card withBorder p={0} className="tech-steps" data-help="tech.job.checklist">
      <Group justify="space-between" px={14} py={12} className="tech-steps-head">
        <span className="cmx-label">{t('tech.checklist')}</span>
        <Text fz={13} fw={600}>{t('tech.stepsDone', { done, total: job.tasks.length })}</Text>
      </Group>
      {safetyOpen(job.tasks, null).some((s) => !s.assetId) && (
        <div className="tech-safety tech-safety-inline" data-help="tech.safety.steps">
          <div className="cmx-hazard" />
          <Group gap={8} wrap="nowrap" px={14} py={10}><IconLock size={18} style={{ flexShrink: 0 }} /><Text fz={14}>{t('checklist.safetyFirstBody')}</Text></Group>
        </div>
      )}
      {groups.map((g) => {
        const progress = roundProgress(g.tasks.map(state));
        const blocked = safetyOpen(job.tasks, g.assetId).length > 0;
        const plain = g.tasks.some((s) => (s.type ?? 'Check') === 'Check' && !s.beforeStart && !s.photoRequired && !answered(state(s)));
        return (
          <div key={g.key}>
            {(g.title || plain) && (
              <Group justify="space-between" gap="xs" px={14} py={4} className="tech-steps-group" bg={progress === 'red' ? 'var(--mantine-color-red-light)' : progress === 'green' ? 'var(--mantine-color-teal-light)' : undefined}>
                <Text fz="xs" fw={700} c="dimmed">{g.title ?? ''}</Text>
                {plain && !blocked && <Button size="sm" variant="subtle" leftSection={<IconChecks size={16} />} onClick={() => allOk(g.tasks)}>{t('checklist.allOk')}</Button>}
              </Group>
            )}
            {sorted(g.tasks).map((s) => (
              <PhoneStep key={s.id} n={numbers.get(s.id) ?? 0} marks={{ ok: kinds.ok.get(s.id) ?? -1, safety: kinds.safety.get(s.id) ?? -1, reading: kinds.reading.get(s.id) ?? -1, photo: kinds.photo.get(s.id) ?? -1 }} s={s} locked={!s.beforeStart && blocked} bundle={bundle} meters={meters} job={job} photos={(stepPhotos[s.id] ?? 0) + job.files.filter((f) => f.workOrderTaskId === s.id).length}
                onChange={(p) => onChange(s.id, p)} onPhoto={(f) => onPhoto(s.id, f)} />
            ))}
          </div>
        );
      })}
    </Card>
  );
}

/** One step as a large numbered row (0.29.3): a 32 px number (a check once answered), 15 px text, 48 px inputs and answer buttons. */
function PhoneStep({ n, marks, s, locked, bundle, meters: allMeters, job, photos, onChange, onPhoto }: {
  n: number; marks: { ok: number; safety: number; reading: number; photo: number }; s: TechStep; locked: boolean; bundle?: TechBundle; meters: TechPlaces['meters']; job: TechJob; photos: number; onChange: (p: Payload) => void; onPhoto: (f: File) => void;
}) {
  const { t } = useTranslation();
  const camera = useRef<HTMLInputElement>(null);
  const [remarks, setRemarks] = useState(s.remarks ?? '');
  const [reading, setReading] = useState(s.reading ?? '');
  const [text, setText] = useState(s.textValue ?? '');
  const [meterId, setMeterId] = useState<string | null>(s.meterId ?? null);
  const point = bundle?.points?.find((p) => p.id === s.measurementPointId);
  const type = s.type ?? 'Check';
  const st = state(s);
  const assetId = s.assetId ?? job.asset?.id;
  const meters = allMeters.filter((m) => m.assetId === assetId);
  const unit = s.unit ?? point?.unit ?? (type === 'Meter' ? meters.find((m) => m.id === (s.meterId ?? meterId))?.unit : undefined) ?? '';
  const saveValue = (raw: string | number) => {
    const v = typeof raw === 'number' ? raw : raw.trim() === '' ? null : Number(raw.replace(',', '.'));
    if (v === null) { if (s.value !== null && s.value !== undefined) onChange({ isDone: false }); return; }
    if (Number.isNaN(v) || v === s.value) return;
    if (tooBig(v)) { notifyError(new Error(t('checklist.valueTooBig'))); return; }
    if (point && outOfRange(point, v)) { notifyError(new Error(rangeMessage(point, t))); return; }
    if (type === 'Meter' && !s.meterId && !meterId) { notifyError(new Error(t('checklist.chooseMeter'))); return; }
    onChange({ value: v, meterId: type === 'Meter' && !s.meterId && meterId ? meterId : undefined });
  };
  const isDone = answered(st);
  const normal = point ? normalRange({ ...point, unit: point.unit ?? (unit || null), decimals: s.decimals ?? point.decimals }) : null;
  return (
    <div className="tech-step" data-locked={locked || undefined} data-done={isDone || undefined}>
      <Group gap={12} wrap="nowrap" align="flex-start">
        <span className="tech-step-num" data-done={isDone}>{isDone ? <IconCheck size={18} stroke={3} aria-hidden /> : n}</span>
        <div style={{ flex: 1, minWidth: 0 }}>
          <Group gap={6} wrap="nowrap" align="flex-start" mih={32}>
            {s.beforeStart && <IconShieldCheck size={18} color="var(--cmx-warning)" style={{ marginTop: 5, flexShrink: 0 }} aria-label={t('tech.safety.title')} />}
            {locked && <IconLock size={16} style={{ marginTop: 6, flexShrink: 0 }} />}
            <Text fz={15} lh="22px" className="tech-step-text" style={{ flex: 1, paddingTop: 5 }}>{s.description}</Text>
            {s.followUpNumber && <span style={{ marginTop: 6 }}><StatusChip tone="warning" label={t('checklist.followUp', { number: s.followUpNumber })} /></span>}
          </Group>
          <Stack gap={8} mt={8}>
            {type === 'Check' && <div {...helpFirst(marks.ok, 'tech.checklist.first-ok')} {...helpFirst(marks.safety, 'tech.safety.first-ok')}>{s.type === undefined
              ? <Checkbox size="md" label={t('checklist.ok')} checked={s.isDone} disabled={locked} onChange={(e) => onChange({ isDone: e.currentTarget.checked })} />
              : <AnswerButtons value={st.answer} disabled={locked} fullWidth large onChange={onChange} />}</div>}
            {(type === 'Number' || type === 'Meter') && (
              <Stack gap={4}>
                <Group gap="xs" wrap="nowrap">
                  {type === 'Meter' && !s.meterId && (
                    <Select size="lg" w={150} placeholder={t('checklist.chooseMeter')} data={meters.map((m) => ({ value: m.id, label: `${m.name} (${m.unit})` }))} value={meterId} onChange={setMeterId} disabled={locked} />
                  )}
                  <NumberInput {...helpFirst(marks.reading, 'tech.checklist.reading')} key={`v:${s.value ?? ''}`} size="lg" className="tech-value" style={{ flex: 1 }} inputMode="decimal" disabled={locked} defaultValue={s.value ?? ''} decimalScale={s.decimals ?? point?.decimals ?? 2}
                    suffix={unit ? ` ${unit}` : undefined} placeholder={t('checklist.value')} aria-label={s.description} onBlur={(e) => saveValue(e.currentTarget.value.replace(unit, ''))} />
                  {st.level && st.level !== 'Normal' && <StatusChip size="md" tone={toneOfColor(levelColor(st.level))} label={t(`checklist.levels.${st.level}`)} />}
                </Group>
                {normal && <Text {...helpFirst(marks.reading, 'tech.checklist.range')} fz={12} c="var(--cmx-label)">{t('tech.normal')} <span dir="ltr" className="cmx-code">{normal}</span></Text>}
              </Stack>
            )}
            {type === 'Text' && (
              <TextInput size="lg" disabled={locked} maxLength={1000} placeholder={t('checklist.answer')} value={text} onChange={(e) => setText(e.currentTarget.value)}
                onBlur={() => { const v = text.trim(); if (v !== (s.textValue ?? '')) onChange(v ? { text: v } : { isDone: false }); }} />
            )}
            {/* Remarks get the full width (the placeholder was clipped beside the reading box at 360 px); reading, photo and count share the next row. */}
            <TextInput size="lg" placeholder={t('tech.remarks')} maxLength={2000} value={remarks} onChange={(e) => setRemarks(e.currentTarget.value)}
              onBlur={() => { if (remarks !== (s.remarks ?? '')) onChange({ remarks }); }} />
            <Group gap="xs" wrap="nowrap">
              <TextInput size="lg" style={{ flex: 1, minWidth: 0 }} placeholder={t('tech.reading')} maxLength={100} value={reading} onChange={(e) => setReading(e.currentTarget.value)}
                onBlur={() => { if (reading.trim() !== (s.reading ?? '')) onChange({ reading: reading.trim() }); }} />
              <ActionIcon {...helpFirst(marks.photo, 'tech.checklist.photo')} size={50} variant={s.photoRequired && photos === 0 ? 'filled' : 'default'} color={s.photoRequired && photos === 0 ? 'orange' : undefined} aria-label={t('checklist.addPhoto')}
                onClick={() => camera.current?.click()}><IconCamera size={22} /></ActionIcon>
              {photos > 0 && <Badge size="md" variant="light">{photos}</Badge>}
              <input ref={camera} type="file" accept="image/*" capture="environment" hidden onChange={(e) => { const f = e.currentTarget.files?.[0]; if (f) onPhoto(f); e.currentTarget.value = ''; }} />
            </Group>
            {failed(st) && !s.followUpNumber && <Text fz="xs" c="orange">{t('checklist.followUpOnSync')}</Text>}
          </Stack>
        </div>
      </Group>
    </div>
  );
}
