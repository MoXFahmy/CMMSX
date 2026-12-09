import { useEffect, useMemo, useState } from 'react';
import { Alert, Anchor, Button, Checkbox, Group, Loader, Modal, NumberInput, ScrollArea, SegmentedControl, Select, Stack, Text, TextInput } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { ApiError, get, post } from '@/api/client';
import { FREQ_UNITS, type AdoptAsset, type AdoptInput, type AdoptResult, type AdoptSite, type FailureModeTaskView, type FrequencyUnit, type PmTaskListItem } from '@/api/types';
import { notifyError, toIsoDate } from '@/components/utils';
import { ADOPT_MAX_LEAD_DAYS, ADOPT_STYLE_NAME, adoptCode, adoptOtherErrors, adoptPmCount, adoptSummary, clipName, earliestStart, type AdoptStyle } from './fmea';

const NO_INTERVAL = new Set(['RunToFailure', 'Redesign']);

/**
 * "Make template and PMs" (0.39.0) on a saved task: a work template (new, from the task, or an existing one) and, for a task with an interval, PMs on the
 * category's assets: one per asset, or one round per site. Run to failure and redesign make a template only. Everything is made at once or not at all;
 * the answer lists the template and the PMs with links. A refusal marks the fields it names; any other reason the server gives is listed above the summary.
 */
export function AdoptDialog({ modeId, categoryCode, modeSequence, task, onClose, onDone }: {
  modeId: string; categoryCode: string; modeSequence: number; task: FailureModeTaskView; onClose: () => void; onDone: () => void;
}) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const hasInterval = !NO_INTERVAL.has(task.strategy);
  const sites = useQuery({ queryKey: ['fmea-adopt-assets', modeId, task.id], queryFn: () => get<AdoptSite[]>(`/failure-modes/${modeId}/tasks/${task.id}/adopt-assets`), enabled: hasInterval, gcTime: 0 });
  const templates = useQuery({ queryKey: ['pm-tasks'], queryFn: () => get<PmTaskListItem[]>('/pm-tasks') });
  const [source, setSource] = useState<'new' | 'existing'>(task.template ? 'existing' : 'new');
  const [existingId, setExistingId] = useState<string | null>(task.template?.id ?? null);
  const [code, setCode] = useState(adoptCode(categoryCode, modeSequence, task.sequence));
  const [name, setName] = useState(clipName(task.description));
  const [ticked, setTicked] = useState<Set<string> | null>(null);
  const [style, setStyle] = useState<AdoptStyle>('perAsset');
  const [frequency, setFrequency] = useState<number | ''>(task.frequency ?? '');
  const [unit, setUnit] = useState<FrequencyUnit>(task.unit ?? 'Month');
  const [startDate, setStartDate] = useState<Date | null>(new Date());
  const [startEdited, setStartEdited] = useState(false);
  const [leadDays, setLeadDays] = useState<number | ''>(7);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState<AdoptResult | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});

  // Every asset starts ticked, once the list has arrived.
  useEffect(() => {
    if (sites.data && ticked === null) setTicked(new Set(sites.data.flatMap((s) => s.assets.map((a) => a.id))));
  }, [sites.data, ticked]);

  const chosen = ticked ?? new Set<string>();
  const ticksPerSite = (sites.data ?? []).map((s) => s.assets.filter((a) => chosen.has(a.id)).length);
  const pms = hasInterval ? adoptPmCount(style, ticksPerSite) : 0;
  const newTemplate = source === 'new';
  const intervalOk = typeof frequency === 'number' && frequency >= 1;
  const ready = (newTemplate ? code.trim() !== '' && name.trim() !== '' : !!existingId) && (pms === 0 || intervalOk);

  const toggle = (ids: string[], on: boolean) => setTicked((cur) => { const next = new Set(cur ?? []); ids.forEach((id) => (on ? next.add(id) : next.delete(id))); return next; });

  const submit = async () => {
    setBusy(true); setErrors({});
    const body: AdoptInput = {
      existingTemplateId: newTemplate ? null : existingId, code: newTemplate ? code.trim() : null, name: newTemplate ? name.trim() : null,
      assetIds: pms > 0 ? [...chosen] : null, style: ADOPT_STYLE_NAME[style], frequency: pms > 0 && intervalOk ? frequency : null, unit: pms > 0 && intervalOk ? unit : null,
      startDate: pms > 0 && startEdited ? toIsoDate(startDate) : null, leadDays: pms > 0 && typeof leadDays === 'number' ? leadDays : null,
    };
    try {
      const r = await post<AdoptResult>(`/failure-modes/${modeId}/tasks/${task.id}/adopt`, body);
      setDone(r);
      await Promise.all(['fmea-mode', 'fmea-modes', 'fmea-categories', 'pm-tasks', 'pm-schedules'].map((k) => qc.invalidateQueries({ queryKey: [k] })));
      onDone();
    } catch (err) {
      // A validation answer shows on its fields (and the list of other reasons), not as the generic "validation errors" toast.
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length > 0) setErrors(err.fieldErrors);
      else notifyError(err);
    } finally { setBusy(false); }
  };

  if (done) {
    return (
      <Modal opened onClose={onClose} title={t('fmea.adopt.doneTitle')} size="md">
        <Stack gap="sm">
          <Text fz="sm">{t('fmea.adopt.madeTemplate')}: <Anchor component={Link} to={`/pm/templates/${done.template.id}`} fw={600}>{done.template.code}</Anchor></Text>
          {done.schedules.length > 0 ? (
            <Stack gap={2}>
              <Text fz="sm">{t('fmea.adopt.madePms', { count: done.schedules.length })}</Text>
              <Group gap="sm" wrap="wrap">
                {done.schedules.map((s) => <Anchor key={s.id} component={Link} to={`/pm/schedules/${s.id}`} fz="sm">{s.code}</Anchor>)}
              </Group>
            </Stack>
          ) : <Text fz="sm" c="dimmed">{t('fmea.adopt.noPms')}</Text>}
          <Group justify="flex-end"><Button onClick={onClose}>{t('common.close')}</Button></Group>
        </Stack>
      </Modal>
    );
  }

  const otherErrors = adoptOtherErrors(errors);
  const options = (templates.data ?? []).filter((x) => x.isActive || x.id === task.template?.id).map((x) => ({ value: x.id, label: `${x.code} · ${x.name}` }));
  return (
    <Modal opened onClose={onClose} title={t('fmea.adopt.title')} size="lg" closeOnClickOutside={false}>
      <Stack gap="md">
        <Text fz="sm" c="dimmed" lineClamp={2}>{task.description}</Text>

        <Stack gap="xs">
          <SegmentedControl data-help="fmea.adopt.template" fullWidth value={source} onChange={(v) => setSource(v as 'new' | 'existing')} aria-label={t('fmea.adopt.templateSource')}
            data={[{ value: 'new', label: t('fmea.adopt.newTemplate') }, { value: 'existing', label: t('fmea.adopt.existingTemplate') }]} />
          {newTemplate ? (
            <Group align="flex-start" wrap="wrap" grow>
              <TextInput label={t('common.code')} required maxLength={50} value={code} error={errors.code} onChange={(e) => setCode(e.currentTarget.value)} style={{ flex: '0 0 160px' }} />
              <TextInput label={t('fmea.adopt.templateName')} required maxLength={300} value={name} error={errors.name} onChange={(e) => setName(e.currentTarget.value)} style={{ flex: '1 1 260px' }} />
            </Group>
          ) : (
            <Select label={t('fmea.adopt.templatePick')} searchable required value={existingId} onChange={setExistingId} data={options} nothingFoundMessage={t('common.noRecords')} error={errors.existingTemplateId} />
          )}
        </Stack>

        {hasInterval ? (
          <>
            <Stack gap={6}>
              <Group justify="space-between" wrap="wrap">
                <Text fw={600}>{t('fmea.adopt.assets')}</Text>
                <Group gap="xs">
                  <Button size="compact-xs" variant="subtle" onClick={() => toggle((sites.data ?? []).flatMap((s) => s.assets.map((a) => a.id)), true)}>{t('fmea.adopt.selectAll')}</Button>
                  <Button size="compact-xs" variant="subtle" onClick={() => setTicked(new Set())}>{t('fmea.adopt.selectNone')}</Button>
                </Group>
              </Group>
              {sites.isLoading && <Loader size="sm" />}
              {sites.isError && <Text c="red" fz="sm">{t('fmea.loadFailed')}</Text>}
              {sites.data && sites.data.length === 0 && <Text c="dimmed" fz="sm">{t('fmea.adopt.noAssets')}</Text>}
              {sites.data && sites.data.length > 0 && (
                <ScrollArea.Autosize mah={260} type="auto" offsetScrollbars>
                  <Stack gap="sm">
                    {sites.data.map((s) => <SiteAssets key={s.siteId} site={s} chosen={chosen} onToggle={toggle} />)}
                  </Stack>
                </ScrollArea.Autosize>
              )}
              {errors.assetIds && <Text c="red" fz="sm">{errors.assetIds}</Text>}
            </Stack>

            <Stack gap="xs">
              <SegmentedControl fullWidth value={style} onChange={(v) => setStyle(v as AdoptStyle)} aria-label={t('fmea.adopt.style')}
                data={[{ value: 'perAsset', label: t('fmea.adopt.perAsset') }, { value: 'roundPerSite', label: t('fmea.adopt.roundPerSite') }]} />
              <Text fz="xs" c="dimmed">{t(style === 'perAsset' ? 'fmea.adopt.perAssetHint' : 'fmea.adopt.roundPerSiteHint')}</Text>
              <Group gap="sm" align="flex-end" wrap="wrap">
                <NumberInput data-help="fmea.adopt.every" w={110} label={t('fmea.every')} min={1} max={1000} allowDecimal={false} allowNegative={false} value={frequency}
                  error={pms > 0 && !intervalOk ? t('fmea.adopt.intervalNeeded') : errors.frequency}
                  onChange={(v) => setFrequency(typeof v === 'number' ? v : '')} />
                <Select w={130} label={t('pm.unit')} allowDeselect={false} value={unit} error={errors.unit} data={FREQ_UNITS.map((u) => ({ value: u, label: t(`pm.units.${u}`) }))} onChange={(v) => v && setUnit(v as FrequencyUnit)} />
                <DateInput data-help="fmea.adopt.start" w={170} label={t('pm.startDate')} valueFormat="DD MMM YYYY" minDate={earliestStart()} value={startDate} error={errors.startDate}
                  onChange={(d) => { setStartDate(d as Date | null); setStartEdited(true); }} />
                <NumberInput w={130} label={t('pm.leadDays')} min={0} max={ADOPT_MAX_LEAD_DAYS} allowDecimal={false} allowNegative={false} value={leadDays} error={errors.leadDays}
                  onChange={(v) => setLeadDays(typeof v === 'number' ? v : '')} />
              </Group>
            </Stack>
          </>
        ) : <Alert color="gray" variant="light">{t('fmea.adopt.templateOnly')}</Alert>}

        {otherErrors.length > 0 && <Alert color="red" variant="light">{otherErrors.map((m) => <Text key={m} fz="sm">{m}</Text>)}</Alert>}
        <Text fw={600} role="status">{adoptSummary(newTemplate, pms, t)}</Text>
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button data-help="fmea.adopt.save" loading={busy} disabled={!ready} onClick={() => void submit()}>{t(pms > 0 ? 'fmea.adopt.submit' : 'fmea.adopt.submitTemplate')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/** One site of the dialog: a tick for the whole site and a tick per asset, by asset number. */
function SiteAssets({ site, chosen, onToggle }: { site: AdoptSite; chosen: Set<string>; onToggle: (ids: string[], on: boolean) => void }) {
  const ids = useMemo(() => site.assets.map((a: AdoptAsset) => a.id), [site]);
  const count = ids.filter((id) => chosen.has(id)).length;
  return (
    <Stack gap={4}>
      <Checkbox fw={600} label={`${site.siteName} (${count} / ${ids.length})`} checked={count === ids.length && ids.length > 0} indeterminate={count > 0 && count < ids.length}
        onChange={(e) => onToggle(ids, e.currentTarget.checked)} styles={{ label: { fontWeight: 600 } }} />
      <Stack gap={2} ps="lg">
        {site.assets.map((a) => <Checkbox key={a.id} size="xs" label={`${a.assetNumber} · ${a.name}`} checked={chosen.has(a.id)} onChange={(e) => onToggle([a.id], e.currentTarget.checked)} />)}
      </Stack>
    </Stack>
  );
}
