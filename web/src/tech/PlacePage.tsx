import { useEffect, useState } from 'react';
import { modals } from '@mantine/modals';
import { notifications } from '@mantine/notifications';
import { Alert, Anchor, Button, Card, Checkbox, Group, Modal, NumberInput, Select, Stack, Text, TextInput, Textarea, Title } from '@mantine/core';
import { useLocation, useNavigate, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconChevronLeft, IconCurrentLocation, IconGauge, IconId, IconMessageReport } from '@tabler/icons-react';
import type { WorkPriority } from '@/api/types';
import { WoStatusBadge } from '@/components/WorkBadges';
import { fmtDate, fmtDateTime, fmtQty } from '@/components/utils';
import { useTech } from './useTech';
import { helpFirst } from '@/help/shell/anchor';
import { placeText } from '@/components/place/placeText';
import { requestPlace } from './requestPlace';
import type { LatLng } from '@/map/geo';
import { getFix } from '@/map/gps';
import { SpotFields } from '@/pages/work/SpotFields';
import { fixReason, linearAsset, positionSetChange, positionWords, reportFromState, shownPosition, spotFields, type SpotPayload } from './techMap';

const PRIORITIES: WorkPriority[] = ['Low', 'Medium', 'High', 'Urgent'];

/** An asset or location opened by a scan: its open jobs, its meters, and raising a request — all from the phone's copy. */
export function PlacePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { kind = 'asset', id = '' } = useParams();
  const { places, bundle, add, online, mapsOn, map, queue, sent } = useTech();
  // 0.42.0: a long press on the phone's map opens this page with the spot, straight into a request about it, once: the history state is
  // cleared at once, so coming Back to this page doesn't open the request again.
  const here = useLocation();
  const report = reportFromState(here.state);
  const [meter, setMeter] = useState<string | null>(null);
  const [requestOpen, setRequestOpen] = useState(!!report);
  const [spot, setSpot] = useState<LatLng | null>(report);
  useEffect(() => { if (report) navigate(here.pathname, { replace: true, state: null }); }, []); // eslint-disable-line react-hooks/exhaustive-deps
  const asset = kind === 'asset' ? places?.assets.find((a) => a.id === id) : undefined;
  const location = kind === 'location' ? places?.locations.find((l) => l.id === id) : places?.locations.find((l) => l.id === asset?.locationId);
  if (!asset && !(kind === 'location' && location)) {
    return (
      <Stack>
        <Anchor onClick={() => navigate('/tech/scan')}>{t('tech.back')}</Anchor>
        <Text c="dimmed">{t('tech.notOnPhone')}</Text>
        {online && <Anchor href={kind === 'asset' ? `/assets/${id}` : '/locations'}>{t('tech.openInFullApp')}</Anchor>}
      </Stack>
    );
  }
  const jobs = (bundle?.jobs ?? []).filter((j) => kind === 'asset'
    ? j.asset?.id === id || j.roundAssets.some((a) => a.id === id)
    : j.location?.id === id);
  const meters = asset ? (places?.meters ?? []).filter((m) => m.assetId === asset.id) : [];
  const siteId = asset?.siteId ?? location!.siteId;
  const siteName = places?.sites?.find((s) => s.id === siteId)?.name;

  return (
    <Stack gap="sm">
      <Anchor fz="sm" onClick={() => navigate('/tech/scan')}><Group gap={2}><IconChevronLeft size={14} className="mirror-rtl" />{t('tech.scan')}</Group></Anchor>
      <Card withBorder p="sm">
        <Text fz="xs" c="dimmed">{asset ? asset.assetNumber : t('tech.location')}</Text>
        <Title order={4}>{asset ? asset.name : location!.name}</Title>
        {(location?.path || siteName) && <Text fz="xs" c="dimmed">{placeText({ siteName, locationPath: location?.path }, { withSite: true })}</Text>}
      </Card>
      {(asset?.notesToTechnician || location?.notesToTechnician) && (
        <Alert color="yellow" title={t('tech.notesToTech')}>{[asset?.notesToTechnician, location?.notesToTechnician].filter(Boolean).join('\n\n')}</Alert>
      )}
      <Card withBorder p="sm">
        <Text fw={600} mb={6}>{t('tech.openJobsHere')} · {jobs.length}</Text>
        {jobs.length === 0 && <Text fz="sm" c="dimmed">{t('tech.noJobsHere')}</Text>}
        {jobs.map((j) => (
          <Group key={j.id} justify="space-between" py={4} style={{ cursor: 'pointer' }} onClick={() => navigate(`/tech/jobs/${j.id}`)}>
            <Text fz="sm">{j.number} · {j.title}</Text><WoStatusBadge status={j.status} />
          </Group>
        ))}
      </Card>
      {meters.length > 0 && (
        <Card withBorder p="sm">
          <Text fw={600} mb={6}>{t('tech.meters')}</Text>
          {meters.map((m, n) => (
            <Group key={m.id} justify="space-between" py={4}>
              <div><Text fz="sm">{m.name}</Text><Text fz="xs" c="dimmed">{m.currentReading != null ? `${fmtQty(m.currentReading)} ${m.unit} · ${fmtDateTime(m.lastReadAt)}` : t('tech.noReading')}</Text></div>
              <Button {...helpFirst(n, 'tech.place.meter')} size="compact-xs" variant="light" leftSection={<IconGauge size={12} />} onClick={() => setMeter(m.id)}>{t('tech.enterReading')}</Button>
            </Group>
          ))}
        </Card>
      )}
      {mapsOn && map && <PositionCard kind={asset ? 'asset' : 'location'} id={asset ? asset.id : location!.id}
        may={asset ? map.can.assetPosition : map.can.locationPosition} changes={[...sent, ...queue.filter((c) => c.state !== 'failed')]} />}
      <Button data-help="tech.place.report" variant="light" leftSection={<IconMessageReport size={16} />} onClick={() => setRequestOpen(true)}>{t('tech.raiseRequest')}</Button>
      {/* 0.32.0: shown only while readings are available and the person may record nameplates. */}
      {asset && bundle?.nameplate?.enabled && (
        <Button data-help="tech.place.nameplate" variant="light" leftSection={<IconId size={16} />} onClick={() => navigate(`/tech/nameplate/${asset.id}`)}>{t('nameplate.read')}</Button>
      )}

      <ReadingModal meter={meters.find((m) => m.id === meter)} onClose={() => setMeter(null)}
        onSave={(p) => void add({ type: 'reading.add', payload: { meterId: meter, ...p } })} />
      <RequestModal opened={requestOpen} onClose={() => setRequestOpen(false)} withAsset={!!asset}
        spot={spot} onRemoveSpot={() => setSpot(null)} linear={mapsOn && !!asset && linearAsset(asset.id, map)}
        onSave={(p) => void add({ type: 'request.create', payload: { ...p, ...requestPlace({ kind, siteId, assetId: asset?.id ?? null, locationId: location?.id ?? null }) } })} />
    </Stack>
  );
}

function ReadingModal({ meter, onClose, onSave }: { meter?: { name: string; unit: string }; onClose: () => void; onSave: (p: { value: number; note: string | null; confirm: boolean }) => void }) {
  const { t } = useTranslation();
  const [value, setValue] = useState<number | string>('');
  const [note, setNote] = useState('');
  const [confirm, setConfirm] = useState(false);
  return (
    <Modal opened={!!meter} onClose={onClose} title={meter ? `${t('tech.enterReading')} · ${meter.name}` : ''}>
      <Stack>
        <NumberInput data-help="tech.place.meter-value" label={`${t('tech.reading')} (${meter?.unit ?? ''})`} decimalScale={3} value={value} onChange={setValue} data-autofocus />
        <TextInput label={t('common.notes')} value={note} onChange={(e) => setNote(e.currentTarget.value)} />
        <Checkbox label={t('tech.meterReset')} checked={confirm} onChange={(e) => setConfirm(e.currentTarget.checked)} />
        <Button data-help="tech.place.meter-save" disabled={value === ''} onClick={() => { onSave({ value: Number(value), note: note.trim() || null, confirm }); setValue(''); setNote(''); setConfirm(false); onClose(); }}>{t('common.save')}</Button>
      </Stack>
    </Modal>
  );
}

/** A request about the scanned place; with an asset, it can say the asset is down (the stop starts when the request is made, even offline). */
function RequestModal({ opened, onClose, onSave, withAsset, spot, onRemoveSpot, linear }: { opened: boolean; onClose: () => void; withAsset: boolean;
  /** 0.42.0: the spot long-pressed on the map (Remove drops it) and, for a linear asset with maps on, its chainage. */
  spot: LatLng | null; onRemoveSpot: () => void; linear: boolean;
  onSave: (p: { title: string; description: string | null; priority: WorkPriority; assetIsDown?: boolean; symptomId?: string | null } & SpotPayload) => void }) {
  const { t } = useTranslation();
  const { bundle } = useTech();
  const [symptom, setSymptom] = useState<string | null>(null);
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [priority, setPriority] = useState<WorkPriority>('Medium');
  const [down, setDown] = useState(false);
  const [from, setFrom] = useState<number | ''>('');
  const [to, setTo] = useState<number | ''>('');
  return (
    <Modal opened={opened} onClose={onClose} title={t('tech.raiseRequest')}>
      <Stack>
        <TextInput data-help="tech.place.report-text" label={t('tech.whatsWrong')} required maxLength={300} value={title} onChange={(e) => setTitle(e.currentTarget.value)} data-autofocus />
        <Textarea data-help="tech.place.report-description" label={t('common.description')} autosize minRows={2} value={description} onChange={(e) => setDescription(e.currentTarget.value)} />
        <Select data-help="tech.place.report-priority" label={t('priority.label')} data={PRIORITIES.map((p) => ({ value: p, label: t(`priority.${p}`) }))} value={priority} onChange={(v) => setPriority((v as WorkPriority) ?? 'Medium')} />
        {(bundle?.symptoms ?? []).length > 0 && <Select label={t('codes.symptom')} description={t('codes.symptomHint')} clearable searchable
          data={(bundle?.symptoms ?? []).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={symptom} onChange={setSymptom} />}
        {withAsset && <Checkbox data-help="tech.place.report-down" color="red" label={t('downtime.assetIsDown')} description={t('tech.assetIsDownHint')} checked={down} onChange={(e) => setDown(e.currentTarget.checked)} />}
        <SpotFields linear={linear} from={from} to={to} onFrom={setFrom} onTo={setTo} spot={spot} onRemoveSpot={onRemoveSpot} />
        <Button data-help="tech.place.report-send" disabled={!title.trim()} onClick={() => {
          onSave({ title: title.trim(), description: description.trim() || null, priority, ...(withAsset && down ? { assetIsDown: true } : {}), ...(symptom ? { symptomId: symptom } : {}),
            ...spotFields({ spot, from: linear ? from : '', to: linear ? to : '' }) });
          setTitle(''); setDescription(''); setDown(false); setSymptom(null); setFrom(''); setTo(''); onRemoveSpot(); onClose();
        }}>{t('tech.send')}</Button>
      </Stack>
    </Modal>
  );
}

/**
 * 0.42.0 (§6): the asset's or location's position on the phone: the one set from this phone last (how and when), else its own ("Exact"),
 * and **Set to my position** for people who may (it asks first when one is saved). The phone's position is queued once, with its accuracy.
 */
function PositionCard({ kind, id, may, changes }: { kind: 'asset' | 'location'; id: string; may: boolean; changes: { type: string; at: string; payload?: unknown }[] }) {
  const { t } = useTranslation();
  const { map, add } = useTech();
  const [busy, setBusy] = useState(false);
  const shown = shownPosition(kind, id, map, changes);
  const words = positionWords(shown, t, fmtDate);
  if (!shown && !may) return null;
  const setHere = async () => {
    setBusy(true);
    try {
      const fix = await getFix();
      const why = fixReason(fix, navigator.userAgent, t);
      if (why || !fix.ok) { notifications.show({ color: 'orange', message: why }); return; }
      await add(positionSetChange(kind, id, fix));
    } finally { setBusy(false); }
  };
  const press = () => shown
    ? modals.openConfirmModal({ title: t('techMap.replacePosition'), labels: { confirm: t('techMap.replace'), cancel: t('common.cancel') }, onConfirm: () => { void setHere(); } })
    : void setHere();
  return (
    <Card withBorder p="sm">
      <Group justify="space-between" wrap="nowrap" align="flex-start">
        <div style={{ minWidth: 0 }}>
          <Text fw={600}>{t('map.position')}</Text>
          {words && <Text data-help="tech.place.position" fz="xs" c="dimmed">{words.line}</Text>}
          {words?.rough && <Text fz="xs" c="orange">{words.rough}</Text>}
        </div>
        {may && <Button data-help="tech.place.gps" size="xs" variant="light" leftSection={<IconCurrentLocation size={14} />} loading={busy} onClick={press}>{t('techMap.setMyPosition')}</Button>}
      </Group>
    </Card>
  );
}
