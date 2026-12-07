import { useMemo, useState } from 'react';
import { Badge, Button, Card, Group, Modal, NumberInput, Stack, Text, TextInput, Title } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useTranslation } from 'react-i18next';
import dayjs from 'dayjs';
import { IconPlus, IconScan } from '@tabler/icons-react';
import { hoursText, notifyError, notifySuccess } from '@/components/utils';
import { fmtZoned, zonedPickerToIso } from '@/components/zoned';
import { timeOutHours } from '@/lib/toolHours';
import { unitLabel } from '@/pages/inventory/units';
import { findUnit } from './JobUnits';
import { queuedHolder, unitsWithQueued } from './overlay';
import { checkoutPayload, defaultHours, isOverdue, needsHours, pickUnits, returnHoursBad, returnPayload } from './tools';
import { useTech } from './useTech';
import { useOrgZone } from './zone';
import { helpFirst } from '@/help/shell/anchor';
import type { StockUnit, TechJob } from './types';

/** The most days ahead a tool may be due back, as the server allows. */
const MAX_DUE_DAYS = 29;

/** A tool that can be returned from a job or from My tools: `workOrderId` is empty for a tool held by a person alone. */
export type ReturnRow = { checkoutId: string; unitId: string; unitNumber: string; partName: string; outAt: string; workOrderId?: string | null };

/** Return a tool (0.41.0): hours are asked only for a checkout to a job, prefilled the way the server works them out, and the return waits in the queue like any change. */
export function ReturnToolModal({ row, onClose }: { row: ReturnRow | null; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Modal opened={!!row} onClose={onClose} title={t('qual.tools.returnTitle', { unit: row?.unitNumber ?? '' })}>
      {row && <ReturnForm key={row.checkoutId} row={row} onClose={onClose} />}
    </Modal>
  );
}

function ReturnForm({ row, onClose }: { row: ReturnRow; onClose: () => void }) {
  const { t } = useTranslation();
  const { add } = useTech();
  const zone = useOrgZone();
  const now = useMemo(() => new Date().toISOString(), []);
  const max = timeOutHours(row.outAt, now);
  const asks = needsHours(row);
  const [hours, setHours] = useState<number | string>(defaultHours(row.outAt, now, zone));
  const [saving, setSaving] = useState(false);
  const bad = returnHoursBad(asks, hours, max);
  const submit = async () => {
    setSaving(true);
    try {
      await add({ type: 'tool.return', workOrderId: row.workOrderId ?? undefined, payload: returnPayload(row, asks ? Number(hours) : undefined) });
      notifySuccess(t('qual.tools.returned')); onClose();
    } catch (e) { notifyError(e); } finally { setSaving(false); }
  };
  return (
    <Stack>
      <Text fz="sm">{row.unitNumber} · {row.partName}</Text>
      <Text fz="xs" c="dimmed">{t('qual.tools.outAt')}: {fmtZoned(row.outAt, zone)}</Text>
      {asks
        ? <NumberInput label={t('qual.tools.hours')} description={t('qual.tools.hoursHint', { max })} min={0} max={max} step={0.25} decimalScale={2} value={hours} onChange={setHours} data-autofocus />
        : <Text fz="sm" c="dimmed">{t('tech.tools.noHours')}</Text>}
      <Button data-help="tech.tools.return-save" loading={saving} disabled={bad} onClick={() => void submit()}>{t('qual.tools.return')}</Button>
    </Stack>
  );
}

/**
 * The job's tools (0.41.0): the tools planned for it, the ones out on it, Return, and Check out of a tool unit in the crib at the job's site: a scan, or a pick
 * among the units of the planned tools. All of it works offline: a checkout or a return waits in the queue and shows at once.
 */
export function ToolsSection({ job }: { job: TechJob }) {
  const { t } = useTranslation();
  const { stock, bundle, queue, sent, add, fullName } = useTech();
  const zone = useOrgZone();
  const canAct = bundle?.can?.tools ?? false;
  const [checking, setChecking] = useState(false);
  const [code, setCode] = useState('');
  const [unitId, setUnitId] = useState<string | null>(null);
  const [due, setDue] = useState<string | null>(null);
  const [returning, setReturning] = useState<ReturnRow | null>(null);
  const tools = job.tools;
  const siteStores = useMemo(() => new Set((stock?.stores ?? []).filter((s) => s.siteId === job.siteId).map((s) => s.id)), [stock, job.siteId]);
  const crib = useMemo(() => {
    const units = unitsWithQueued(stock?.units ?? [], [...sent, ...queue], bundle?.jobs ?? [], queuedHolder(fullName, t('tech.me'))).filter((u) => siteStores.has(u.storeId));
    const seen = new Set<string>();
    return (tools?.planned ?? []).flatMap((p) => pickUnits(units, p.partId, p.storeId)).filter((u) => !seen.has(u.id) && !!seen.add(u.id));
  }, [stock, sent, queue, bundle?.jobs, fullName, t, siteStores, tools?.planned]);
  if (!tools || (tools.planned.length === 0 && tools.out.length === 0)) return null;
  const partName = (id: string) => stock?.parts.find((p) => p.id === id)?.name ?? tools.planned.find((p) => p.partId === id)?.partName ?? '';
  const storeCode = (id: string) => stock?.stores.find((s) => s.id === id)?.code ?? '';
  const nowDate = new Date();
  const scanned = code.trim() ? findUnit(crib, code) : undefined;
  const chosen: StockUnit | undefined = crib.find((u) => u.id === (scanned?.id ?? unitId));
  const close = () => { setChecking(false); setCode(''); setUnitId(null); setDue(null); };
  const checkOut = async () => {
    if (!chosen) return;
    const dueIso = due ? zonedPickerToIso(`${due} 23:59:00`, zone) ?? undefined : undefined;
    try {
      await add({ type: 'tool.checkout', workOrderId: job.id, payload: { ...checkoutPayload(chosen.id, job.id, dueIso), unitNumber: chosen.assetNumber, partName: partName(chosen.partId) } });
      notifySuccess(t('qual.tools.checkedOut')); close();
    } catch (e) { notifyError(e); }
  };
  return (
    <Card data-help="tech.job.tools"><Stack gap="xs">
      <Group justify="space-between"><Title order={6}>{t('qual.tools.tab')}</Title>
        {canAct && tools.planned.length > 0 && <Button data-help="tech.tools.checkout" size="xs" variant="light" leftSection={<IconPlus size={14} />} onClick={() => setChecking(true)} disabled={!stock} data-in-crib={crib.length}>{t('qual.tools.checkout')}</Button>}</Group>
      {tools.planned.length > 0 && <Stack gap={2}>
        <Text fz="xs" c="dimmed">{t('qual.tools.planned')}</Text>
        {tools.planned.map((p) => (
          <Text key={p.partId} fz="sm">{p.partName} × {p.quantity}{p.plannedHours ? ` · ${hoursText(p.plannedHours)}` : ''}</Text>
        ))}
      </Stack>}
      <Stack gap={4}>
        <Text fz="xs" c="dimmed">{t('qual.tools.out')}</Text>
        {tools.out.length === 0 && <Text fz="sm" c="dimmed">{t('qual.tools.noOut')}</Text>}
        {tools.out.map((o, n) => (
          <Group key={o.checkoutId} justify="space-between" wrap="nowrap" align="flex-start">
            <div style={{ minWidth: 0 }}>
              <Text fz="sm" fw={500} truncate>{o.unitNumber} · {o.partName}</Text>
              <Text fz="xs" c="dimmed">{o.employeeName ? `${o.employeeName} · ` : ''}{fmtZoned(o.outAt, zone)}</Text>
              {o.dueBackAt && <Text fz="xs" c="dimmed">{t('qual.tools.dueBack')}: {fmtZoned(o.dueBackAt, zone)}</Text>}
              {isOverdue(o, nowDate) && <Badge size="xs" color="red" variant="light">{t('qual.tools.state.overdue')}</Badge>}
            </div>
            {canAct && <Button {...helpFirst(n, 'tech.tools.return-job')} size="xs" variant="subtle" onClick={() => setReturning({ checkoutId: o.checkoutId, unitId: o.unitId, unitNumber: o.unitNumber, partName: o.partName, outAt: o.outAt, workOrderId: job.id })}>{t('qual.tools.return')}</Button>}
          </Group>
        ))}
      </Stack>
      <Modal opened={checking} onClose={close} title={t('qual.tools.checkout')}>
        <Stack>
          <TextInput leftSection={<IconScan size={16} />} label={t('techUnits.scan')} placeholder={t('techUnits.scanHint')} value={code} onChange={(e) => setCode(e.currentTarget.value)} data-autofocus />
          {code.trim() && !scanned && <Text fz="sm" c="orange">{t('tech.tools.notInCrib')}</Text>}
          {!code.trim() && crib.length === 0 && <Text fz="sm" c="dimmed">{t('tech.tools.noneInCrib')}</Text>}
          {!code.trim() && crib.length > 0 && (
            <Stack gap={4}>
              <Text fz="sm">{t('qual.tools.checkoutUnit')}</Text>
              {crib.map((u, n) => (
                <Card key={u.id} {...helpFirst(n, 'tech.tools.crib-first')} withBorder p="xs" onClick={() => setUnitId(u.id)} style={{ cursor: 'pointer' }} data-picked={u.id === chosen?.id ? 'true' : 'false'}>
                  <Text fz="sm" fw={u.id === chosen?.id ? 700 : 500}>{unitLabel(u.serialNumber ?? '', null) || u.assetNumber} · {partName(u.partId)} · {storeCode(u.storeId)}</Text>
                </Card>
              ))}
            </Stack>
          )}
          {chosen && <Text fz="sm" fw={600}>{chosen.assetNumber} · {partName(chosen.partId)}</Text>}
          <DateInput label={t('qual.tools.dueBack')} description={t('qual.tools.dueBackHint')} value={due} onChange={setDue} clearable valueFormat="DD MMM YYYY"
            minDate={dayjs().toDate()} maxDate={dayjs().add(MAX_DUE_DAYS, 'day').toDate()} />
          <Button data-help="tech.tools.checkout-save" disabled={!chosen} onClick={() => void checkOut()}>{t('qual.tools.checkout')}</Button>
        </Stack>
      </Modal>
      <ReturnToolModal row={returning} onClose={() => setReturning(null)} />
    </Stack></Card>
  );
}
