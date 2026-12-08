import { useMemo, useRef, useState } from 'react';
import { Alert, Button, Group, Modal, NumberInput, Stack, Text, TextInput, Textarea } from '@mantine/core';
import { DateTimePicker } from '@mantine/dates';
import { useTranslation } from 'react-i18next';
import { api, ApiError, post } from '@/api/client';
import type { PermitAnswer, PermitDetail, PermitTypeRow } from '@/api/types';
import { PERMIT_ANSWERS } from '@/api/types';
import { pick } from '@/components/bilingual';
import { toZonedPicker, wallClockDate, zonedPickerToIso } from '@/components/zoned';
import { dateTimeFormat, notifyError, notifySuccess, notifyWarning } from '@/components/utils';
import { gasLimitLabel } from '@/pages/safety/safety';
import { SignaturePad, type SignatureHandle } from '@/tech/SignaturePad';
import { answerBlocked, closeMissing, gasTestBody, isReading, issueMissing, recentPassedTest, type IssueForm } from './permits';

type Done = { onClose: () => void; onDone: () => Promise<void> };
type Props = Done & { permit: PermitDetail };

/**
 * Runs one move of a permit: a refusal shows as the server worded it (and the permit is read again, so a "changed by someone else" shows what changed).
 * The dialog closes only when the move was made.
 */
function useMove({ onClose, onDone }: Done) {
  const [busy, setBusy] = useState(false);
  const run = async (move: () => Promise<unknown>, done: string) => {
    setBusy(true);
    try {
      await move();
      notifySuccess(done);
      onClose();
      await onDone();
    } catch (e) {
      // A refusal of one field (a holder named only by name, 0.41.0) says its own sentence, not the problem's general title.
      notifyError(e instanceof ApiError && Object.keys(e.fieldErrors).length ? new Error(Object.values(e.fieldErrors).join(' ')) : e);
      await onDone();
    } finally { setBusy(false); }
  };
  return { busy, run };
}

/** The drawn signatures of one dialog: which boxes hold a drawing, and their pictures when it is sent. */
function useSignatures() {
  const pads = useRef<Record<string, SignatureHandle | null>>({});
  const [signed, setSigned] = useState<Record<string, boolean>>({});
  return {
    signed,
    pad: (key: string) => ({
      ref: (h: SignatureHandle | null) => { pads.current[key] = h; },
      onChange: (empty: boolean) => setSigned((s) => (s[key] === !empty ? s : { ...s, [key]: !empty })),
    }),
    blob: (key: string) => pads.current[key]?.toBlob() ?? Promise.resolve(null),
  };
}

/** Yes / No / Not applicable for one question; the chosen answer is shown pressed. */
function AnswerChoice({ value, onChange }: { value: PermitAnswer | null; onChange: (a: PermitAnswer) => void }) {
  const { t } = useTranslation();
  return (
    <Button.Group>
      {PERMIT_ANSWERS.map((a) => (
        <Button key={a} size="xs" color={a === 'No' ? 'red' : a === 'Yes' ? 'teal' : 'gray'} variant={value === a ? 'filled' : 'default'} aria-pressed={value === a} onClick={() => onChange(a)}>
          {t(`permitAnswer.${a}`)}
        </Button>
      ))}
    </Button.Group>
  );
}

/** The readings of a type's gas test, each with its unit and limits. */
function GasFields({ type, values, onChange }: { type: PermitTypeRow; values: Record<string, string>; onChange: (name: string, value: string) => void }) {
  return (
    <Stack gap="xs">
      {type.gasReadings.map((r) => (
        <NumberInput key={r.name} label={`${pick(r.name, r.nameAr)}${r.unit ? ` (${r.unit})` : ''}`} description={gasLimitLabel(r) || undefined} hideControls decimalScale={3}
          value={values[r.name] ?? ''} onChange={(v) => onChange(r.name, v === '' ? '' : String(v))} />
      ))}
    </Stack>
  );
}

/** When a gas test's readings were really taken: now by default, never later than now, on the organization's clock. */
function TakenAt({ value, onChange, now, zone }: { value: string | null; onChange: (v: string | null) => void; now: Date; zone?: string }) {
  const { t } = useTranslation();
  return (
    <DateTimePicker label={t('permits.takenAtPick')} description={t('permits.takenAtHint')} valueFormat={dateTimeFormat()} maxDate={wallClockDate(now, zone)} value={value} onChange={onChange} />
  );
}

const Footer = ({ onClose, busy, disabled, label, color, onGo, dismiss }: { onClose: () => void; busy: boolean; disabled?: boolean; label: string; color?: string; onGo: () => void; dismiss?: string }) => {
  const { t } = useTranslation();
  return (
    <Group justify="flex-end">
      <Button variant="default" onClick={onClose}>{dismiss ?? t('common.cancel')}</Button>
      <Button data-help="permit.dialog.save" color={color} loading={busy} disabled={disabled} onClick={onGo}>{label}</Button>
    </Group>
  );
};

/** Approve a requested permit. */
export function ApproveDialog({ permit, onClose, onDone }: Props) {
  const { t } = useTranslation();
  const { busy, run } = useMove({ onClose, onDone });
  return (
    <Modal opened onClose={onClose} title={t('permits.approve')} size="md">
      <Stack gap="sm">
        <Text fz="sm">{t('permits.approveText', { number: permit.number })}</Text>
        <Footer onClose={onClose} busy={busy} label={t('permits.approve')} onGo={() => void run(() => post(`/permits/${permit.id}/approve`, { rowVersion: permit.rowVersion }), t('permits.approved', { number: permit.number }))} />
      </Stack>
    </Modal>
  );
}

/** The body of the Suspend or Cancel dialog: the reason, and the move. Cancel's dismiss button reads "Keep permit", never a second "Cancel". */
export function ReasonDialogBody({ permit, move, onClose, onDone }: Props & { move: 'suspend' | 'cancel' }) {
  const { t } = useTranslation();
  const { busy, run } = useMove({ onClose, onDone });
  const [reason, setReason] = useState('');
  return (
    <Stack gap="sm">
      <Text fz="sm">{t(`permits.${move}Text`, { number: permit.number })}</Text>
      <Textarea data-help="permit.dialog.reason" label={t('permits.reason')} required autosize minRows={2} maxLength={500} data-autofocus value={reason} onChange={(e) => setReason(e.currentTarget.value)} />
      <Footer onClose={onClose} busy={busy} disabled={!reason.trim()} color={move === 'cancel' ? 'red' : undefined} label={t(`permits.${move}`)}
        dismiss={move === 'cancel' ? t('permits.keepPermit') : undefined}
        onGo={() => void run(() => post(`/permits/${permit.id}/${move}`, { reason: reason.trim(), rowVersion: permit.rowVersion }), t(`permits.${move}Done`, { number: permit.number }))} />
    </Stack>
  );
}

/** Suspend an issued permit, or cancel one not yet issued: both give a reason. */
export function ReasonDialog({ permit, move, onClose, onDone }: Props & { move: 'suspend' | 'cancel' }) {
  const { t } = useTranslation();
  return (
    <Modal opened onClose={onClose} title={t(`permits.${move}`)} size="md">
      <ReasonDialogBody permit={permit} move={move} onClose={onClose} onDone={onDone} />
    </Modal>
  );
}

/** Record a gas test on a live permit, with the time its readings were really taken. A reading out of limits on an issued permit suspends it. */
export function GasTestDialog({ permit, zone, onClose, onDone }: Props & { zone?: string }) {
  const { t } = useTranslation();
  const { busy, run } = useMove({ onClose, onDone });
  const type = permit.type;
  const now = useMemo(() => new Date(), []);
  const [readings, setReadings] = useState<Record<string, string>>({});
  const [instrument, setInstrument] = useState('');
  const [takenAt, setTakenAt] = useState<string | null>(() => toZonedPicker(now.toISOString(), zone));
  const complete = type.gasReadings.length > 0 && type.gasReadings.every((r) => isReading(readings[r.name]));
  const go = () => run(async () => {
    const r = await post<{ passed: boolean; suspended: boolean }>(`/permits/${permit.id}/gas-tests`, gasTestBody(type.gasReadings, readings, instrument, takenAt, zone));
    if (r.suspended) notifyWarning(t('permits.gasSuspended'));
  }, t('permits.gasRecorded'));
  return (
    <Modal opened onClose={onClose} title={t('permits.recordGas')} size="md">
      <Stack gap="sm">
        {type.gasReadings.length === 0 && <Text fz="sm" c="dimmed">{t('permits.noGasReadings')}</Text>}
        <TextInput label={t('permits.instrument')} maxLength={100} value={instrument} onChange={(e) => setInstrument(e.currentTarget.value)} />
        <TakenAt value={takenAt} onChange={setTakenAt} now={now} zone={zone} />
        <GasFields type={type} values={readings} onChange={(n, v) => setReadings((r) => ({ ...r, [n]: v }))} />
        <Footer onClose={onClose} busy={busy} disabled={!complete} label={t('permits.recordGas')} onGo={() => void go()} />
      </Stack>
    </Modal>
  );
}

/** Close a permit: the receiver's hand-back (work done, area clear) and the issuer's signature. */
export function CloseDialog({ permit, onClose, onDone }: Props) {
  const { t } = useTranslation();
  const { busy, run } = useMove({ onClose, onDone });
  const sig = useSignatures();
  const [note, setNote] = useState('');
  const [handBackName, setHandBackName] = useState(permit.holder.name);
  const missing = closeMissing({ handBackSigned: !!sig.signed.handBack, issuerSigned: !!sig.signed.issuer, handBackName }, t);
  const go = () => run(async () => {
    const [handBack, issuer] = await Promise.all([sig.blob('handBack'), sig.blob('issuer')]);
    if (!handBack || !issuer) throw new Error(t('safety.wo.signFirst'));
    const fd = new FormData();
    fd.set('rowVersion', permit.rowVersion);
    fd.set('note', note.trim());
    fd.set('handBackName', handBackName.trim());
    fd.set('handBack', handBack, 'signature.png');
    fd.set('issuer', issuer, 'signature.png');
    await api(`/permits/${permit.id}/close`, { method: 'POST', body: fd });
  }, t('permits.closeDone', { number: permit.number }));
  return (
    <Modal opened onClose={onClose} title={t('permits.close')} size="lg">
      <Stack gap="sm">
        <Text fz="sm">{t('permits.closeText', { number: permit.number })}</Text>
        <Textarea label={t('permits.closeNote')} autosize minRows={2} maxLength={500} value={note} onChange={(e) => setNote(e.currentTarget.value)} />
        <TextInput data-help="permit.dialog.hand-back" label={t('permits.handBackBy')} required maxLength={200} value={handBackName} onChange={(e) => setHandBackName(e.currentTarget.value)} />
        <SignaturePad label={t('permits.handBackSignature')} {...sig.pad('handBack')} />
        <SignaturePad label={t('permits.issuerSignature')} {...sig.pad('issuer')} />
        <Missing lines={missing} />
        <Footer onClose={onClose} busy={busy} disabled={missing.length > 0} label={t('permits.close')} onGo={() => void go()} />
      </Stack>
    </Modal>
  );
}

/** What is still needed before a move can be made, one line each (read by screen readers too, since the button is off). */
function Missing({ lines }: { lines: string[] }) {
  const { t } = useTranslation();
  if (lines.length === 0) return null;
  return (
    <Alert color="gray" variant="light" title={t('permits.stillNeeded')} role="status">
      <Stack gap={2}>{lines.map((l) => <Text key={l} fz="sm">{l}</Text>)}</Stack>
    </Alert>
  );
}

/** The body of the Issue / Re-issue dialog (a separate component so it can be shown without the modal). */
/** `zone`: the organization's time zone: the "valid until" box shows and reads that zone's clock, so it agrees with the times on the permit. */
export function IssueBody({ permit, type, zone, onClose, onDone }: Props & { type: PermitTypeRow; zone?: string }) {
  const { t } = useTranslation();
  const { busy, run } = useMove({ onClose, onDone });
  const sig = useSignatures();
  const now = useMemo(() => new Date(), []);
  const reissue = !!permit.history.firstIssuedAt;
  const [answers, setAnswers] = useState<(PermitAnswer | null)[]>(() => type.questions.map(() => null));
  const [readings, setReadings] = useState<Record<string, string>>({});
  const [instrument, setInstrument] = useState('');
  const [takenAt, setTakenAt] = useState<string | null>(() => toZonedPicker(now.toISOString(), zone));
  const [validTo, setValidTo] = useState<string | null>(null);
  const [receiverName, setReceiverName] = useState(permit.holder.name);
  const [extraNames, setExtraNames] = useState<string[]>(() => type.extraSignatures.map(() => ''));
  const recent = recentPassedTest(permit.gasTests, now);
  const form: IssueForm = {
    answers, readings, recentTest: recent, issuerSigned: !!sig.signed.issuer, receiverSigned: !!sig.signed.receiver,
    extraSigned: type.extraSignatures.map((_, i) => !!sig.signed[`extra${i}`]), extraNames,
  };
  const missing = issueMissing(form, type, t);
  const blocked = answerBlocked(answers);
  const go = () => run(async () => {
    const fd = new FormData();
    fd.set('rowVersion', permit.rowVersion);
    fd.set('answers', JSON.stringify(answers));
    const test = gasTestBody(type.gasReadings, readings, instrument, takenAt, zone);
    if (test.readings.length > 0) fd.set('gasTest', JSON.stringify(test));
    const until = zonedPickerToIso(validTo, zone);
    if (until) fd.set('validTo', until);
    fd.set('receiverName', receiverName.trim());
    const pictures: [string, Blob | null][] = await Promise.all(['issuer', 'receiver', ...type.extraSignatures.map((_, i) => `extra${i}`)].map(async (k) => [k, await sig.blob(k)] as [string, Blob | null]));
    for (const [key, blob] of pictures) {
      if (!blob) throw new Error(t('safety.wo.signFirst'));
      fd.set(key, blob, 'signature.png');
    }
    extraNames.forEach((n, i) => fd.set(`extraName${i}`, n.trim()));
    await api(`/permits/${permit.id}/issue`, { method: 'POST', body: fd });
  }, t(reissue ? 'permits.reissued' : 'permits.issued', { number: permit.number }));
  return (
    <Stack gap="md">
      {permit.contractorNote && <Alert color="yellow" variant="light">{permit.contractorNote}</Alert>}
      {type.questions.length > 0 && (
        <Stack data-help="permit.dialog.questions" gap="xs">
          <Text fw={600}>{t('permits.questions')}</Text>
          {type.questions.map((q, i) => (
            <Group key={i} justify="space-between" wrap="nowrap" align="flex-start">
              <Text fz="sm" style={{ flex: 1 }}>{pick(q.text, q.textAr)}</Text>
              <AnswerChoice value={answers[i]} onChange={(a) => setAnswers((all) => all.map((x, j) => (j === i ? a : x)))} />
            </Group>
          ))}
          {blocked && <Alert color="red" variant="light">{t('permits.answerBlocked')}</Alert>}
        </Stack>
      )}
      {type.gasReadings.length > 0 && (
        <Stack gap="xs">
          <Text fw={600}>{t('permits.gasTest')}</Text>
          <Text fz="sm" c={recent ? 'teal' : 'dimmed'}>{recent ? t('permits.gasOnFile') : type.gasTestRequired ? t('permits.gasNeeded') : t('permits.gasOptional')}</Text>
          <TextInput label={t('permits.instrument')} maxLength={100} value={instrument} onChange={(e) => setInstrument(e.currentTarget.value)} />
          <TakenAt value={takenAt} onChange={setTakenAt} now={now} zone={zone} />
          <GasFields type={type} values={readings} onChange={(n, v) => setReadings((r) => ({ ...r, [n]: v }))} />
        </Stack>
      )}
      <DateTimePicker label={t('permits.validUntil')} description={t('permits.validHint', { hours: type.maxValidityHours })} placeholder={t('permits.validDefault', { hours: type.maxValidityHours })} clearable
        valueFormat={dateTimeFormat()} minDate={wallClockDate(now, zone)} maxDate={wallClockDate(new Date(now.getTime() + type.maxValidityHours * 3600000), zone)} value={validTo} onChange={setValidTo} />
      <Stack gap="sm">
        <Text fw={600}>{t('permits.signatures')}</Text>
        <SignaturePad label={t('permits.issuerSignature')} {...sig.pad('issuer')} />
        <TextInput label={t('permits.receiverName')} maxLength={200} value={receiverName} onChange={(e) => setReceiverName(e.currentTarget.value)} />
        <SignaturePad label={t('permits.receiverSignature')} {...sig.pad('receiver')} />
        {type.extraSignatures.map((r, i) => (
          <Stack key={i} gap="xs">
            <TextInput label={t('permits.extraName', { role: pick(r.name, r.nameAr) })} required maxLength={200} value={extraNames[i] ?? ''}
              onChange={(e) => { const v = e.currentTarget.value; setExtraNames((all) => all.map((x, j) => (j === i ? v : x))); }} />
            <SignaturePad label={pick(r.name, r.nameAr)} {...sig.pad(`extra${i}`)} />
          </Stack>
        ))}
      </Stack>
      <Missing lines={missing} />
      <Footer onClose={onClose} busy={busy} disabled={missing.length > 0 || blocked} label={t(reissue ? 'permits.reissue' : 'permits.issue')} onGo={() => void go()} />
    </Stack>
  );
}

/** Issue a permit, or re-issue a suspended one (a new round of answers, gas test and signatures). */
export function IssueDialog({ permit, zone, onClose, onDone }: Props & { zone?: string }) {
  const { t } = useTranslation();
  return (
    <Modal opened onClose={onClose} title={t(permit.history.firstIssuedAt ? 'permits.reissue' : 'permits.issue')} size="lg">
      <IssueBody permit={permit} type={permit.type} zone={zone} onClose={onClose} onDone={onDone} />
    </Modal>
  );
}
