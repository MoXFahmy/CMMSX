import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { AccessWindowsList, StoppedBadge } from '@/components/AccessWindowsEditor';
import { ActionIcon, Alert, Anchor, Badge, Button, Card, Checkbox, Divider, Group, Modal, NumberInput, Select, Stack, Switch, Text, TextInput, Textarea, Title } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useNavigate, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import dayjs from 'dayjs';
import { IconCamera, IconPhoto, IconChevronLeft, IconClock, IconId, IconMicrophone, IconSparkles } from '@tabler/icons-react';
import { HOLD_REASONS, type HoldReason } from '@/api/types';
import { PriorityBadge, WoStatusBadge } from '@/components/WorkBadges';
import { fmtDate, fmtDateTime, hoursText, notifyError } from '@/components/utils';
import { downFor } from '@/components/downtime';
import { JobUnits } from './JobUnits';
import { ToolsSection } from './ToolsSection';
import { crewChanges, mayLogCrew, wholeCrew, type CrewEdit, type LaborPayload } from './crew';
import { queuedHolder, withQueued } from './overlay';
import { shrink } from '@/components/photos';
import { dueLabel } from './due';
import { dueTone, jobPageBottom } from './jobLayout';
import { JobBar } from './JobBar';
import { CodeText } from '@/components/CodeText';
import { StatusChip } from '@/components/StatusChip';
import { codeOptions } from '@/components/codes';
import { AiConfidenceMark, CodeSuggestions, type AiCodePicks } from '@/components/CodeSuggestions';
import type { CodeSuggestion } from '@/components/codeSuggest';
import { LastJobsStrip } from '@/components/LastJobsStrip';
import { aiCodeConfidence } from '@/components/aiReport';
import { causeOptions, chipNames, jobLastJobs, jobSuggestions, missingCodes, neededCodes, symptomChange } from './jobCodes';
import { alreadySigned, needsLabour, safetyOpen, staleCompletions, stepProblems } from './complete';
import { Checklist } from './Checklist';
import { SafetySection } from './SafetySection';
import { lockGate, lockStartBlock, permitGate } from './safety';
import { SignaturePad, type SignatureHandle } from './SignaturePad';
import { useTech } from './useTech';
import { PausedNotice } from './PausedNotice';
import { JobParts } from './StockPages';
import { JobActions, StopCard } from './JobExtras';
import { JobMap } from './JobMap';
import type { TechJob } from './types';
import type { AiReportResult } from '@/components/aiReport';
import { aiChanges, aiEnabled, defaultTicks, partStore } from './aiFill';
import { dictate, speechAvailable } from './speech';
import { fillReport } from './api';
import { placeText } from '@/components/place/placeText';

/** One job: checklist, hours, photos, comments, and start / hold / complete — all of it works without signal. */
export function JobPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const navigate = useNavigate();
  const { bundle, places, queue, sent, add, addAll, online, fullName } = useTech();
  const base = bundle?.jobs.find((j) => j.id === id);
  // Sent changes first (they are older), then those still waiting.
  const canIssue = bundle?.can?.issueStock ?? true;
  const job = useMemo(() => (base ? withQueued(base, [...sent, ...queue], { canIssue, points: bundle?.points, myName: queuedHolder(fullName, t('tech.me')), me: bundle?.employeeId }) : undefined), [base, sent, queue, canIssue, bundle?.points, fullName, t, bundle?.employeeId]);
  const siteName = places?.sites?.find((s) => s.id === job?.siteId)?.name;
  const [hoursOpen, setHoursOpen] = useState(false);
  const [holdOpen, setHoldOpen] = useState(false);
  const [completeOpen, setCompleteOpen] = useState(false);
  const [comment, setComment] = useState('');
  const photoInput = useRef<HTMLInputElement>(null);
  const galleryInput = useRef<HTMLInputElement>(null);

  if (!job) return <Stack><Anchor onClick={() => navigate('/tech')}>{t('tech.back')}</Anchor><Text data-help="tech.job.gone" c="dimmed">{t('tech.jobGone')}</Text></Stack>;
  const change = (type: string, payload: unknown) => add({ type, workOrderId: job.id, payload });
  // Safety steps first (0.13.0): the work doesn't start until they are answered.
  const safetyBlocked = safetyOpen(job.tasks, null).some((s) => !s.assetId);
  // Permits and locks (0.40.0): the server's start gate, offline. The permit must be issued and the locks on and checked at the time the button is pressed.
  const start = () => {
    if (safetyBlocked) return notifyError(new Error(t('checklist.safetyFirstBody')));
    const now = new Date();
    const permits = permitGate(job, now);
    const locks = lockStartBlock(job, now);
    const why = [permits.length > 0 && t('tech.safety.gate.startPermit', { items: permits.join('; ') }), locks.length > 0 && t('tech.safety.gate.startLocks', { items: locks.join('; ') })].filter(Boolean);
    if (why.length > 0) return notifyError(new Error(why.join(' ')));
    void change('status.change', { status: 'InProgress' });
  };
  const addStepPhoto = async (taskId: string, f: File) => {
    const stepText = job.tasks.find((s) => s.id === taskId)?.description;
    try { await add({ type: 'photo.add', workOrderId: job.id, payload: { kind: 'photo', taskId, stepText } }, { blob: await shrink(f), fileName: f.name.replace(/\.\w+$/, '') + '.jpg' }); }
    catch (e) { notifyError(e); }
  };

  const addPhoto = async (files: FileList | null) => {
    for (const f of Array.from(files ?? [])) {
      try { await add({ type: 'photo.add', workOrderId: job.id, payload: { kind: 'photo' } }, { blob: await shrink(f), fileName: f.name.replace(/\.\w+$/, '') + '.jpg' }); }
      catch (e) { notifyError(e); }
    }
    for (const input of [photoInput.current, galleryInput.current]) if (input) input.value = '';
  };
  const due = dueLabel(job.dueDate, job.dueAt);
  // As the stop card below reads it: the asset's open stop, or the job's own stop not yet ended.
  const assetDown = job.asset ? (job.asset.downSince ?? (job.downtime && !job.downtime.endedAt ? job.downtime.startedAt : null)) : null;
  const hasInfo = !!(job.asset || job.location?.path || job.teamName || job.group || job.description || job.symptomId || job.failureCodeId || job.remedyId);

  return (
    <Stack gap="sm" className="tech-job" pb={jobPageBottom}>
      <PausedNotice />
      <Group gap={4} wrap="nowrap" ms={-8}>
        <ActionIcon size={48} variant="subtle" color="gray" aria-label={t('tech.backToJobs')} onClick={() => navigate('/tech')}><IconChevronLeft size={22} className="mirror-rtl" /></ActionIcon>
        <div style={{ minWidth: 0 }}>
          <Text fz={16} fw={600} lh="22px"><CodeText>{job.number}</CodeText></Text>
          <Text fz={12} c="var(--cmx-label)" truncate>{t(`workType.${job.type}`)}</Text>
        </div>
      </Group>
      <Group gap={8} data-help="tech.job.status">
        {due && <StatusChip size="md" tone={dueTone(job.dueDate, job.dueAt, new Date())} label={t('tech.dueChip', { date: due })} />}
        <PriorityBadge value={job.priority} />
        <WoStatusBadge status={job.status} />
        {job.partsReady && <span data-help="tech.parts.ready" style={{ display: 'inline-flex' }}><StatusChip size="md" tone="running" label={t('techStock.partsReady')} /></span>}
      </Group>
      <Title order={1} fz={22} lh="28px" fw={600}>{job.title}</Title>
      {hasInfo && (
        <Card withBorder p={14}>
          <Stack gap={4}>
            {job.asset && (
              <Group justify="space-between" align="flex-start" wrap="nowrap" gap={12}>
                <div style={{ minWidth: 0 }}>
                  <Text fz={18} fw={600} lh="24px"><CodeText>{job.asset.assetNumber}</CodeText></Text>
                  <Text fz={15} fw={500}>{job.asset.name}</Text>
                </div>
                <StatusChip tone={assetDown ? 'stopped' : 'running'} label={t(assetDown ? 'tech.assetDown' : 'tech.assetRunning')} />
              </Group>
            )}
            {job.asset && bundle?.nameplate?.enabled && (
              <Button size="xs" variant="light" leftSection={<IconId size={14} />} style={{ alignSelf: 'flex-start' }}
                onClick={() => navigate(`/tech/nameplate/${job.asset!.id}`)}>{t('nameplate.read')}</Button>
            )}
            {(job.location?.path || siteName) && <Text fz={12} c="var(--cmx-label)">{placeText({ siteName, locationPath: job.location?.path }, { withSite: true })}</Text>}
            {job.teamName && <Text fz="xs" c="dimmed">{t('tech.team', { team: job.teamName })}</Text>}
            <JobCodes job={job} />
            {job.group && <Text fz="xs" c="dimmed">{t('tech.inGroup', { number: job.group.number })}</Text>}
            {job.description && <Text fz={15} mt={6} style={{ whiteSpace: 'pre-wrap' }}>{job.description}</Text>}
          </Stack>
        </Card>
      )}
      <JobMap job={job} />
      {job.asset?.downSince && (
        <Alert color="red" title={t('downtime.downSince', { when: fmtDateTime(job.asset.downSince), for: downFor(job.asset.downSince, new Date()) })} />
      )}
      {(job.onlyWhenStopped || (job.accessWindows?.length ?? 0) > 0) && (
        <Card><Stack gap={6}><StoppedBadge show={job.onlyWhenStopped} /><AccessWindowsList windows={job.accessWindows} /></Stack></Card>
      )}
      {job.safetyNotes && (
        <Card withBorder p={0} className="tech-safety">
          <div className="cmx-hazard" />
          <Stack gap={4} px={14} py={12}>
            <span className="cmx-label tech-safety-label">{t('tech.safetyBeforeStart')}</span>
            <Text fz={15} lh="22px" style={{ whiteSpace: 'pre-wrap' }}>{job.safetyNotes}</Text>
          </Stack>
        </Card>
      )}
      {(job.asset?.notesToTechnician || job.location?.notesToTechnician) && (
        <Alert color="yellow" data-help="tech.job.notes" title={t('tech.notesToTech')}>{[job.asset?.notesToTechnician, job.location?.notesToTechnician].filter(Boolean).join('\n\n')}</Alert>
      )}

      {job.group && job.group.comments.length > 0 && (
        <Card withBorder p="sm"><Stack gap={6}>
          <Text fw={600}>{t('tech.groupComments', { number: job.group.number })}</Text>
          {job.group.comments.slice(0, 10).map((c, i) => <div key={i}><Text fz="xs" c="dimmed">{c.userName} · {fmtDateTime(c.createdAt)}</Text><Text fz="sm" style={{ whiteSpace: 'pre-wrap' }}>{c.body}</Text></div>)}
        </Stack></Card>
      )}

      {job.tasks.length > 0 && (
        <Checklist job={job} bundle={bundle} meters={places?.meters ?? []} stepPhotos={job.stepPhotos} onChange={(taskId, p) => void change('task.update', { taskId, ...p })} onPhoto={(taskId, f) => void addStepPhoto(taskId, f)} />
      )}

      <SafetySection job={job} />
      <StopCard job={job} />
      <JobParts job={job} />
      <JobUnits job={job} />
      <ToolsSection job={job} />
      <JobActions job={job} />

      <Card withBorder p="sm" data-help="tech.job.hours">
        <Group justify="space-between" mb={6}>
          <Text fw={600}>{t('tech.myHours')} · {hoursText(job.myLabor.reduce((a, l) => a + l.hours + l.overtimeHours, 0))}</Text>
          <Button data-help="tech.job.log-hours" size="sm" variant="light" leftSection={<IconClock size={16} />} onClick={() => setHoursOpen(true)}>{t('tech.logHours')}</Button>
        </Group>
        {job.myLabor.map((l, i) => <Text key={i} fz="sm">{fmtDate(l.workDate)} · {hoursText(l.hours)}{l.overtimeHours ? ` + ${hoursText(l.overtimeHours)} ${t('unit.overtime')}` : ''}{l.notes ? ` · ${l.notes}` : ''}</Text>)}
      </Card>

      <Card withBorder p="sm" data-help="tech.job.photos">
        <Group justify="space-between" mb={6}>
          <Text fw={600}>{t('tech.photos')}</Text>
          <Group gap={6}>
            {/* The camera, or photos already on the phone (capture alone opens only the camera on Android). */}
            <Button data-help="tech.job.camera" size="sm" variant="light" leftSection={<IconCamera size={16} />} onClick={() => photoInput.current?.click()}>{t('tech.takePhoto')}</Button>
            <Button data-help="tech.job.pick-photo" size="sm" variant="default" leftSection={<IconPhoto size={16} />} onClick={() => galleryInput.current?.click()}>{t('tech.pickPhoto')}</Button>
          </Group>
          <input ref={photoInput} type="file" accept="image/*" capture="environment" hidden onChange={(e) => void addPhoto(e.currentTarget.files)} />
          <input ref={galleryInput} type="file" accept="image/*" multiple hidden onChange={(e) => void addPhoto(e.currentTarget.files)} />
        </Group>
        {job.files.map((f) => <Text key={f.id} fz="sm">{f.isSignature ? `✍ ${f.signedBy ?? ''}` : f.fileName}</Text>)}
        {(job.templateDocuments?.length ?? 0) > 0 && <Stack gap={2} mt={6} data-help="tech.job.docs">
          <Text fz="xs" c="dimmed">{online ? t('tech.templateDocs') : t('tech.templateDocsOffline')}</Text>
          {job.templateDocuments!.map((d) => online
            ? <Anchor key={d.id} fz="sm" href={`/api/attachments/${d.id}/content`} target="_blank" rel="noopener">{d.fileName}</Anchor>
            : <Text key={d.id} fz="sm" c="dimmed">{d.fileName}</Text>)}
        </Stack>}
        {job.pendingPhotos + job.pendingSignatures > 0 && <StatusChip tone="warning" size="md" label={t('tech.photosWaiting', { count: job.pendingPhotos + job.pendingSignatures })} />}
      </Card>

      <Card withBorder p="sm" data-help="tech.job.comment">
        <Text fw={600} mb={6}>{t('tech.comments')}</Text>
        <Group align="flex-end" wrap="nowrap">
          <Textarea data-help="tech.comment.text" size="lg" style={{ flex: 1 }} autosize minRows={1} placeholder={t('tech.addComment')} value={comment} onChange={(e) => setComment(e.currentTarget.value)} />
          <Button data-help="tech.comment.send" disabled={!comment.trim()} onClick={() => { void change('comment.add', { body: comment.trim() }); setComment(''); }}>{t('tech.send')}</Button>
        </Group>
        <Stack gap={6} mt="sm">
          {job.comments.map((c, i) => <div key={i}><Text fz="xs" c="dimmed">{c.userName ?? t('tech.me')} · {fmtDateTime(c.createdAt)}</Text><Text fz="sm" style={{ whiteSpace: 'pre-wrap' }}>{c.body}</Text></div>)}
        </Stack>
      </Card>
      {bundle?.can?.createWorkOrders && <Anchor fz="xs" ta="center" onClick={() => navigate('/tech/new-work-order')}>{t('techJob.newWorkOrder')}</Anchor>}

      <HoursModal opened={hoursOpen} onClose={() => setHoursOpen(false)} onSave={(p) => void change('labor.add', p)}
        crew={mayLogCrew(bundle, job) ? job.crew : undefined} me={bundle?.employeeId}
        job={mayLogCrew(bundle, job) ? job : undefined} onSaveAll={(ps) => void addAll(ps.map((payload) => ({ type: 'labor.add', workOrderId: job.id, payload })))} />
      <HoldModal opened={holdOpen} noteRequired={!!bundle?.completionRules.holdNote} onClose={() => setHoldOpen(false)} onSave={(p) => void change('status.change', { status: 'OnHold', ...p })} />
      <CompleteSheet opened={completeOpen} job={job} onClose={() => setCompleteOpen(false)} onDone={() => navigate('/tech')} />
      <JobBar status={job.status} onStart={start} onHold={() => setHoldOpen(true)} onFinish={() => setCompleteOpen(true)} />
    </Stack>
  );
}

export function HoursModal({ opened, onClose, onSave, crew, me, initialDate, job, onSaveAll }: {
  opened: boolean; onClose: () => void; onSave: (p: { workDate: string; hours: number; overtimeHours: number; notes: string | null; employeeId?: string }) => void;
  /** A crew leader picks whose hours these are (0.11.0); empty for everyone else. */
  crew?: { employeeId: string; name: string }[]; me?: string;
  /** The day the hours are for (My day, 0.19.0); today when not given. */
  initialDate?: string;
  /** Whole crew (0.41.0): with the job and `onSaveAll`, the person who may log for the crew can log the same hours for each person of it at once, one entry each. */
  job?: TechJob; onSaveAll?: (payloads: LaborPayload[]) => void;
}) {
  const { t } = useTranslation();
  const [who, setWho] = useState<string | null>(me ?? null);
  const [date, setDate] = useState<Date | null>(initialDate ? new Date(`${initialDate}T12:00:00`) : new Date());
  const [hours, setHours] = useState<number | string>(1);
  const [ot, setOt] = useState<number | string>(0);
  const [notes, setNotes] = useState('');
  const [whole, setWhole] = useState(false);
  const [unticked, setUnticked] = useState<Set<string>>(new Set());
  // A row follows the hours above until it is edited by hand.
  const [edits, setEdits] = useState<Record<string, CrewEdit>>({});
  const total = Number(hours || 0) + Number(ot || 0);
  const canWhole = !!job && !!onSaveAll;
  const { rows, ticked, ok: wholeOk } = canWhole ? wholeCrew(job!, Number(hours || 0), Number(ot || 0), edits, unticked) : { rows: [], ticked: new Set<string>(), ok: false };
  const reset = () => { setNotes(''); setEdits({}); setUnticked(new Set()); setWhole(false); };
  const setEdit = (id: string, part: CrewEdit) => setEdits((x) => ({ ...x, [id]: { ...x[id], ...part } }));
  const day = date ? dayjs(date).format('YYYY-MM-DD') : '';
  return (
    <Modal opened={opened} onClose={onClose} title={t('tech.logHours')}>
      <Stack>
        {canWhole && rows.length > 0 && <Switch data-help="tech.hours.crew" label={t('tech.crew.whole')} description={t('tech.crew.wholeHint')} checked={whole} onChange={(e) => setWhole(e.currentTarget.checked)} />}
        {!whole && crew && crew.length > 0 && (
          <Select label={t('techJob.whoseHours')} data={[...(me && !crew.some((c) => c.employeeId === me) ? [{ value: me, label: t('tech.me') }] : []),
            ...crew.map((c) => ({ value: c.employeeId, label: c.employeeId === me ? `${c.name} (${t('tech.me')})` : c.name }))]} value={who} onChange={setWho} />
        )}
        <DateInput label={t('tech.date')} value={date} onChange={(v) => setDate(v ? new Date(v) : null)} minDate={dayjs().subtract(30, 'day').toDate()} maxDate={new Date()} valueFormat="DD MMM YYYY" />
        <Group grow>
          <NumberInput data-help="tech.hours.hours" label={t('tech.hours')} min={0} max={24} step={0.25} decimalScale={2} value={hours} onChange={setHours} data-autofocus />
          <NumberInput label={t('tech.overtime')} min={0} max={24} step={0.25} decimalScale={2} value={ot} onChange={setOt} />
        </Group>
        {whole && (
          <Stack gap={6} data-crew-rows={rows.length}>
            {rows.map((r) => (
              <Group key={r.employeeId} wrap="nowrap" align="flex-end" gap={6}>
                <Checkbox checked={ticked.has(r.employeeId)} aria-label={r.name} onChange={(e) => { const on = e.currentTarget.checked; setUnticked((x) => { const n = new Set(x); if (on) n.delete(r.employeeId); else n.add(r.employeeId); return n; }); }}
                  label={r.employeeId === me ? `${r.name} (${t('tech.me')})` : r.name} style={{ flex: 1, minWidth: 0 }} />
                <NumberInput w={78} aria-label={`${r.name} ${t('tech.hours')}`} min={0} max={24} step={0.25} decimalScale={2} value={r.hours} disabled={!ticked.has(r.employeeId)} onChange={(v) => setEdit(r.employeeId, { hours: v })} />
                <NumberInput w={78} aria-label={`${r.name} ${t('tech.overtime')}`} min={0} max={24} step={0.25} decimalScale={2} value={r.overtimeHours} disabled={!ticked.has(r.employeeId)} onChange={(v) => setEdit(r.employeeId, { overtime: v })} />
              </Group>
            ))}
            {ticked.size === 0 && <Text fz="xs" c="orange">{t('tech.crew.tickOne')}</Text>}
          </Stack>
        )}
        <Textarea label={t('common.notes')} autosize value={notes} onChange={(e) => setNotes(e.currentTarget.value)} />
        <Stack gap={0} data-help="tech.hours.save">
        {whole
          ? <Button disabled={!date || !wholeOk} onClick={() => { onSaveAll!(crewChanges(rows, ticked, { workDate: day, notes: notes.trim() || null }, me)); reset(); onClose(); }}>{t('tech.crew.save', { count: ticked.size })}</Button>
          : <Button disabled={!date || total <= 0 || total > 24} onClick={() => {
              onSave({ workDate: dayjs(date).format('YYYY-MM-DD'), hours: Number(hours || 0), overtimeHours: Number(ot || 0), notes: notes.trim() || null,
                ...(who && who !== me ? { employeeId: who } : {}) });
              setNotes(''); onClose();
            }}>{t('common.save')}</Button>}
        </Stack>
      </Stack>
    </Modal>
  );
}

function HoldModal({ opened, noteRequired, onClose, onSave }: { opened: boolean; noteRequired: boolean; onClose: () => void; onSave: (p: { holdReason: HoldReason; note: string | null }) => void }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState<HoldReason | null>(null);
  const [note, setNote] = useState('');
  return (
    <Modal opened={opened} onClose={onClose} title={t('tech.hold')}>
      <Stack>
        <Select data-autofocus data-help="tech.hold.reason" label={t('tech.holdReason')} data={HOLD_REASONS.map((r) => ({ value: r, label: t(`holdReason.${r}`) }))} value={reason} onChange={(v) => setReason(v as HoldReason)} />
        <Textarea label={t('common.notes')} required={noteRequired} autosize value={note} onChange={(e) => setNote(e.currentTarget.value)} />
        <Button data-help="tech.hold.save" disabled={!reason || (noteRequired && !note.trim())} onClick={() => { onSave({ holdReason: reason!, note: note.trim() || null }); setNote(''); onClose(); }}>{t('tech.hold')}</Button>
      </Stack>
    </Modal>
  );
}

/** Completion: notes, cause, failure code, downtime, and up to two signatures. Signatures are queued first, then the completion. */
function CompleteSheet({ opened, job, onClose, onDone }: { opened: boolean; job: TechJob; onClose: () => void; onDone: () => void }) {
  const { t, i18n } = useTranslation();
  const { bundle, add, queue, discard, fullName, online } = useTech();
  const rules = bundle?.completionRules;
  const [notes, setNotes] = useState('');
  const [cause, setCause] = useState('');
  const [failure, setFailure] = useState<string | null>(job.failureCodeId ?? null);
  const [remedy, setRemedy] = useState<string | null>(job.remedyId ?? null);
  const [symptom, setSymptom] = useState<string | null>(job.symptomId ?? null);
  // AI report (0.15.0): dictation adds to Work done; Fill with AI suggests the fields; hours and parts stay ticked boxes until completion.
  const [ai, setAi] = useState<AiReportResult | null>(null);
  const [ticks, setTicks] = useState<{ hours: boolean; parts: string[] }>({ hours: false, parts: [] });
  const [filling, setFilling] = useState(false);
  const [canDictate, setCanDictate] = useState(false);
  const [listening, setListening] = useState(false);
  useEffect(() => { if (opened) void speechAvailable().then(setCanDictate); }, [opened]);
  const canIssue = !!bundle?.can?.issueStock;
  const listen = async () => {
    setListening(true);
    try { const heard = await dictate(i18n.language === 'ar' ? 'ar' : 'en'); if (heard) setNotes((n) => (n.trim() ? `${n.trimEnd()} ${heard}` : heard)); }
    finally { setListening(false); }
  };
  const fill = async () => {
    setFilling(true);
    try {
      const r = await fillReport(job.id, notes);
      setAi(r);
      if (r.workDone?.trim()) setNotes(r.workDone);
      if (r.causeDetails?.trim()) setCause(r.causeDetails);
      if (r.symptom) setSymptom(r.symptom.id);
      if (r.cause) setFailure(r.cause.id);
      if (r.remedy) setRemedy(r.remedy.id);
      setTicks(defaultTicks(job, r, canIssue));
    } catch (e) { notifyError(e); } finally { setFilling(false); }
  };
  const logsHours = !!ai?.hours && ticks.hours;
  const [down, setDown] = useState(false);
  const [downtime, setDowntime] = useState<number | string>('');
  const [signer, setSigner] = useState('');
  const [saving, setSaving] = useState(false);
  const mine = useRef<SignatureHandle>(null);
  const theirs = useRef<SignatureHandle>(null);
  // Codes (0.31.0): chips from the bundle's history, causes paired with the symptom picked here, and the organization's required codes.
  // With a stop on the downtime log the server counts the asset as down.
  const assetWasDown = job.downtime ? true : down;
  const chips = jobSuggestions(bundle, job, { symptom, failure });
  const need = neededCodes(rules, job, assetWasDown);
  const aiPicks: AiCodePicks = ai ? aiCodeConfidence(ai) : {};
  const problems = [
    rules?.notes && !notes.trim() && t('tech.rule.notes'),
    ...missingCodes(rules, job, { symptom, failure, remedy, assetWasDown }, t),
    rules?.labour && needsLabour(job) && !logsHours && t('tech.rule.labour'),
    rules?.allSteps && job.tasks.some((x) => !x.isDone) && t('tech.rule.allSteps'),
    // Every lock needs a full cycle before the work is completed (0.40.0, B4).
    ...(() => { const locks = lockGate(job); return locks.length > 0 ? [t('tech.safety.gate.completeLocks', { items: locks.join('; ') })] : []; })(),
    ...(() => { const sp = stepProblems(job, queue, { readings: rules?.readings });
      return [sp.safety.length > 0 && t('tech.rule.safety', { steps: sp.safety.join(', ') }), sp.photos.length > 0 && t('tech.rule.photos', { steps: sp.photos.join(', ') }), sp.readings.length > 0 && t('tech.rule.readings', { steps: sp.readings.join(', ') })]; })(),
  ].filter(Boolean) as string[];

  const submit = async () => {
    setSaving(true);
    try {
      // Completing again after a refusal: drop the refused completion, and don't send signatures already given.
      for (const old of staleCompletions(queue, job.id)) await discard(old);
      // The AI's hours and parts the technician kept ticked go first, as the usual changes.
      if (ai) for (const c of aiChanges(job, ai, ticks, canIssue, dayjs().format('YYYY-MM-DD'))) await add({ type: c.type, workOrderId: job.id, payload: c.payload });
      const a = alreadySigned(fullName ?? '', job.files, queue, job.id, fullName) ? null : await mine.current?.toBlob();
      if (a) await add({ type: 'photo.add', workOrderId: job.id, payload: { kind: 'signature' } }, { blob: a, fileName: 'signature-technician.png' });
      const b = alreadySigned(signer.trim(), job.files, queue, job.id, fullName) ? null : await theirs.current?.toBlob();
      if (b) await add({ type: 'photo.add', workOrderId: job.id, payload: { kind: 'signature', signedBy: signer.trim() || null } }, { blob: b, fileName: 'signature.png' });
      await add({ type: 'status.change', workOrderId: job.id, payload: {
        status: 'Completed', completionNotes: notes.trim() || null, causeNotes: cause.trim() || null, failureCodeId: failure, remedyId: remedy,
        ...symptomChange(job, symptom),
        // With a stop on the asset's downtime log, the server fills the downtime from the stop.
        ...(job.downtime ? {} : { assetWasDown: down, downtimeHours: down && downtime !== '' ? Number(downtime) : null }),
      } });
      onClose(); onDone();
    } finally { setSaving(false); }
  };

  return (
    <Modal opened={opened} onClose={onClose} title={t('tech.complete')} fullScreen>
      <Stack maw={560} mx="auto">
        <Textarea data-help="tech.complete.work-done" label={t('tech.workDone')} autosize minRows={3} required={rules?.notes} value={notes} onChange={(e) => setNotes(e.currentTarget.value)}
          rightSection={canDictate ? <ActionIcon data-help="tech.complete.dictate" variant="subtle" size="lg" loading={listening} aria-label={t('tech.dictate')} onClick={() => void listen()}><IconMicrophone size={20} /></ActionIcon> : undefined} />
        {aiEnabled(bundle) && (
          <Group justify="space-between" gap="xs">
            {ai ? <Badge variant="light" color="violet" leftSection={<IconSparkles size={12} />}>{t('ai.fromAi')}</Badge> : <span />}
            <Button data-help="tech.complete.ai" size="xs" variant="light" color="violet" leftSection={<IconSparkles size={14} />} loading={filling}
              disabled={!online || !notes.trim()} onClick={() => void fill()}>{t('tech.fillWithAi')}</Button>
          </Group>
        )}
        {aiEnabled(bundle) && !online && <Text fz="xs" c="dimmed">{t('tech.aiNeedsConnection')}</Text>}
        {ai && (ai.hours || ai.parts.length > 0) && (
          <Card withBorder padding="sm" data-help="tech.complete.ai-ticks"><Stack gap={6}>
            {ai.hours ? <Checkbox label={t('tech.logHoursForMe', { hours: ai.hours })} checked={ticks.hours} onChange={(e) => { const on = e.currentTarget.checked; setTicks((x) => ({ ...x, hours: on })); }} /> : null}
            {ai.parts.map((p) => canIssue && partStore(job, p.partId)
              ? <Checkbox key={p.partId} label={t('ai.usePart', { qty: p.quantity, part: `${p.partNumber} · ${p.name}` })} checked={ticks.parts.includes(p.partId)}
                  onChange={(e) => { const on = e.currentTarget.checked; setTicks((x) => ({ ...x, parts: on ? [...x.parts, p.partId] : x.parts.filter((y) => y !== p.partId) })); }} />
              : <Text key={p.partId} fz="sm" c="dimmed">{t('ai.usePart', { qty: p.quantity, part: `${p.partNumber} · ${p.name}` })}</Text>)}
          </Stack></Card>
        )}
        <Textarea data-help="tech.complete.cause" label={t('tech.cause')} autosize value={cause} onChange={(e) => setCause(e.currentTarget.value)} />
        <LastJobsStrip jobs={jobLastJobs(bundle, job)} folded plain />
        <CodeHints pick={aiPicks.symptomId} value={symptom} suggestions={chips.symptom} names={chipNames(bundle?.symptoms)} onPick={setSymptom}>
          <Select label={t('codes.symptom')} clearable searchable data={codeOptions(bundle?.symptoms ?? [], [], null, t)} value={symptom} onChange={setSymptom} required={need.symptom} />
        </CodeHints>
        {/* Causes most often found with the symptom picked here, and remedies most often used for the cause, come first (0.14.0). */}
        <CodeHints pick={aiPicks.failureCodeId} value={failure} suggestions={chips.cause} names={chipNames(bundle?.failureCodes)} onPick={setFailure}>
          <Select data-help="tech.complete.code" label={t('tech.failureCode')} clearable searchable data={causeOptions(bundle, symptom, t)} value={failure} onChange={setFailure} required={need.cause} />
        </CodeHints>
        <CodeHints pick={aiPicks.remedyId} value={remedy} suggestions={chips.remedy} names={chipNames(bundle?.remedies)} onPick={setRemedy}>
          <Select label={t('codes.remedy')} clearable searchable data={codeOptions(bundle?.remedies ?? [], bundle?.codePairs?.causeRemedy ?? [], failure, t)}
            value={remedy} onChange={setRemedy} required={need.remedy} />
        </CodeHints>
        {job.downtime
          ? <Alert color="gray" variant="light" title={t('tech.assetWasDown')}>
              {job.downtime.endedAt
                ? t('downtime.fromLogEnded', { start: fmtDateTime(job.downtime.startedAt), end: fmtDateTime(job.downtime.endedAt) })
                : t('tech.stopFromLog', { start: fmtDateTime(job.downtime.startedAt) })}
            </Alert>
          : <>
              <Switch label={t('tech.assetWasDown')} checked={down} onChange={(e) => setDown(e.currentTarget.checked)} />
              {down && <NumberInput label={t('tech.downtime')} min={0} decimalScale={2} value={downtime} onChange={setDowntime} />}
            </>}
        <Divider />
        <div data-help="tech.complete.my-signature"><SignaturePad ref={mine} label={t('tech.mySignature')} /></div>
        <TextInput data-help="tech.complete.signer" label={t('tech.signerName')} value={signer} onChange={(e) => setSigner(e.currentTarget.value)} maxLength={200} />
        <div data-help="tech.complete.their-signature"><SignaturePad ref={theirs} label={t('tech.theirSignature')} /></div>
        {problems.length > 0 && <Alert color="orange">{problems.map((p) => <Text key={p} fz="sm">{p}</Text>)}</Alert>}
        <Group grow>
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button data-help="tech.complete.send" loading={saving} disabled={problems.length > 0} onClick={() => void submit()}>{t('tech.complete')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/**
 * A code picker (children) with, under it (0.31.0), how sure "Fill with AI" was of the code it filled in (while the field still
 * holds it) and the suggestion chips, as on the web; a press shows a chip's reason.
 */
function CodeHints({ pick, value, suggestions, names, onPick, children }: {
  pick?: AiCodePicks[keyof AiCodePicks]; value: string | null; suggestions: CodeSuggestion[]; names: Record<string, string>; onPick: (id: string) => void;
  children: ReactNode;
}) {
  return (
    <Stack gap={6}>
      {children}
      {pick && pick.id === value && <div><AiConfidenceMark confidence={pick.confidence} /></div>}
      <CodeSuggestions suggestions={suggestions} names={names} selected={value} onPick={onPick} touch />
    </Stack>
  );
}

/** The job's symptom, cause and remedy (0.14.0), as the phone's lists name them. */
function JobCodes({ job }: { job: TechJob }) {
  const { t } = useTranslation();
  const { bundle } = useTech();
  const name = (list: { id: string; code: string; name: string }[] | undefined, id?: string | null) => {
    const c = id ? list?.find((x) => x.id === id) : undefined;
    return c ? `${c.code} · ${c.name}` : null;
  };
  const lines = ([['codes.symptom', name(bundle?.symptoms, job.symptomId)], ['codes.cause', name(bundle?.failureCodes, job.failureCodeId)], ['codes.remedy', name(bundle?.remedies, job.remedyId)]] as const)
    .filter(([, v]) => v);
  if (lines.length === 0) return null;
  return <>{lines.map(([k, v]) => <Text key={k} fz="xs" c="dimmed">{t(k)}: {v}</Text>)}</>;
}

