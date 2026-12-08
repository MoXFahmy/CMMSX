import { useEffect, useState } from 'react';
import { Alert, Button, Card, Group, Loader, NumberInput, Select, SimpleGrid, Stack, Switch, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { ApiError, get, post, put } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { notifyError, notifySuccess } from '@/components/utils';
import type { StockClass } from '@/pages/inventory/stockLevels';
import { CLASS_ORDER, DEFAULT_DRAFT, SERVICE_LEVEL_CHOICES, canSave, seedDraft, toPayload, validate, type Problem, type StockDraft, type StockRunResult, type StockSettingsDoc } from './stockSettings';

/** A problem is the form's own (a locale key with its values) or the server's words for the field. */
export type Errors = Partial<Record<string, Problem | string>>;
const errorText = (e: Problem | string | undefined, t: TFunction): string | undefined => (e === undefined ? undefined : typeof e === 'string' ? e : t(`stockSettings.${e.key}`, e.values));

/** Settings > Stock optimisation (0.38.0): service levels, history, delivery time, ordering, slow and obsolete days, critical spares and approval. Needs settings.manage (the tab is only shown then). */
export function StockSettings() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const { data: doc, isError, error, refetch } = useQuery({ queryKey: ['stock-settings'], queryFn: () => get<StockSettingsDoc>('/settings/stock') });
  const [draft, setDraft] = useState<StockDraft>(DEFAULT_DRAFT);
  const [errors, setErrors] = useState<Errors>({});
  const [busy, setBusy] = useState<'save' | 'run' | null>(null);
  const [outcome, setOutcome] = useState<StockRunResult | null>(null);
  const [seeded, setSeeded] = useState(false);
  // Seeded once from the server; a later refetch (window focus, after a save) leaves unsaved edits alone.
  useEffect(() => { const first = seedDraft(seeded, doc); if (first) { setSeeded(true); setDraft(first); } }, [doc, seeded]);

  const save = async () => {
    if (!canSave(seeded, busy)) return;
    const problems = validate(draft);
    if (Object.keys(problems).length) { setErrors(problems); return; }
    setErrors({}); setBusy('save');
    try {
      await put<StockSettingsDoc>('/settings/stock', toPayload(draft));
      notifySuccess(t('stockSettings.saved'));
      await qc.invalidateQueries({ queryKey: ['stock-settings'] });
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fieldErrors).length) setErrors(e.fieldErrors); else notifyError(e);
    } finally { setBusy(null); }
  };
  const recalculate = async () => {
    setBusy('run');
    try {
      setOutcome(await post<StockRunResult>('/stock-optimisation/recalculate'));
      notifySuccess(t('stockSettings.recalculated'));
      await Promise.all([qc.invalidateQueries({ queryKey: ['stock-levels'] }), qc.invalidateQueries({ queryKey: ['stock-changes'] })]);
    } catch (e) { notifyError(e); } // a run already going answers 409 with its own message
    finally { setBusy(null); }
  };
  if (isError && !seeded) return <Alert color="red" variant="light" role="alert"><Group justify="space-between"><Text fz="sm">{error instanceof Error ? error.message : t('stockSettings.loadFailed')}</Text><Button size="xs" variant="default" onClick={() => void refetch()}>{t('stockSettings.retry')}</Button></Group></Alert>;
  if (!seeded) return <Group justify="center" p="xl"><Loader size="sm" aria-label={t('stockSettings.loading')} /></Group>;
  return <StockSettingsView draft={draft} errors={errors} busy={busy} outcome={outcome} canRecalculate={can(P.inventoryManage)}
    onChange={(patch) => { setDraft((d) => ({ ...d, ...patch })); setErrors({}); }} onSave={save} onRecalculate={recalculate} />;
}

/** The page as it reads. A blank number field is '' while it is being retyped; a blank ordering cost means off. */
export function StockSettingsView({ draft, errors, busy, outcome, canRecalculate, onChange, onSave, onRecalculate }: {
  draft: StockDraft; errors: Errors; busy: 'save' | 'run' | null; outcome: StockRunResult | null; canRecalculate: boolean; onChange: (patch: Partial<StockDraft>) => void; onSave: () => void; onRecalculate: () => void;
}) {
  const { t } = useTranslation();
  const choices = SERVICE_LEVEL_CHOICES.map((c) => ({ value: String(c), label: `${c}%` }));
  const classes = CLASS_ORDER.map((v) => ({ value: v, label: t(`criticality.${v}`) }));
  const num = (key: keyof StockDraft) => (v: number | string) => onChange({ [key]: v === '' ? '' : Number(v) } as Partial<StockDraft>);
  const err = (key: keyof StockDraft) => errorText(errors[key], t);
  return (
    <Stack gap="lg" maw={920}>
      <Text fz="sm" c="dimmed">{t('stockSettings.intro')}</Text>

      <Card>
        <Title order={5}>{t('stockSettings.serviceTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="md">{t('stockSettings.serviceHint')}</Text>
        <SimpleGrid data-help="settings.stock.service" cols={{ base: 1, xs: 2, md: 4 }} spacing="md">
          {CLASS_ORDER.map((c: StockClass) => (
            <Select key={c} label={t(`criticality.${c}`)} aria-label={t('stockSettings.serviceFor', { class: t(`criticality.${c}`) })} data={choices} value={String(draft.serviceLevels[c])} allowDeselect={false}
              onChange={(v) => v && onChange({ serviceLevels: { ...draft.serviceLevels, [c]: Number(v) } })} />
          ))}
        </SimpleGrid>
        {err('serviceLevels') && <Text fz="sm" c="red" mt="xs" role="alert">{err('serviceLevels')}</Text>}
      </Card>

      <Card>
        <Title order={5}>{t('stockSettings.ordersTitle')}</Title>
        <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md" mt="sm">
          <NumberInput label={t('stockSettings.historyMonths')} description={t('stockSettings.historyHint')} value={draft.historyMonths} min={6} max={36} allowDecimal={false} clampBehavior="none"
            error={err('historyMonths')} onChange={num('historyMonths')} />
          <NumberInput label={t('stockSettings.leadTime')} description={t('stockSettings.leadTimeHint')} value={draft.defaultLeadTimeDays} min={1} max={365} allowDecimal={false} clampBehavior="none"
            error={err('defaultLeadTimeDays')} onChange={num('defaultLeadTimeDays')} />
          <NumberInput label={t('stockSettings.cover')} description={t('stockSettings.coverHint')} value={draft.orderCoverDays} min={7} max={365} allowDecimal={false} clampBehavior="none"
            error={err('orderCoverDays')} onChange={num('orderCoverDays')} />
          <NumberInput label={t('stockSettings.orderingCost')} description={t('stockSettings.orderingCostHint')} value={draft.orderingCost} min={0} decimalScale={2} clampBehavior="none"
            error={err('orderingCost')} onChange={num('orderingCost')} />
          <NumberInput label={t('stockSettings.holding')} description={t('stockSettings.holdingHint')} value={draft.holdingRatePercent} min={1} max={100} allowDecimal={false} suffix="%" clampBehavior="none"
            error={err('holdingRatePercent')} onChange={num('holdingRatePercent')} />
        </SimpleGrid>
      </Card>

      <Card>
        <Title order={5}>{t('stockSettings.slowTitle')}</Title>
        <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md" mt="sm">
          <NumberInput label={t('stockSettings.slowDays')} description={t('stockSettings.slowDaysHint')} value={draft.slowMovingDays} min={30} max={730} allowDecimal={false} clampBehavior="none"
            error={err('slowMovingDays')} onChange={num('slowMovingDays')} />
          <NumberInput label={t('stockSettings.obsoleteDays')} description={t('stockSettings.obsoleteDaysHint')} value={draft.obsoleteDays} min={31} max={1825} allowDecimal={false} clampBehavior="none"
            error={err('obsoleteDays')} onChange={num('obsoleteDays')} />
          <NumberInput label={t('stockSettings.minimum')} description={t('stockSettings.minimumHint')} value={draft.criticalSpareMinimum} min={1} max={100} allowDecimal={false} clampBehavior="none"
            error={err('criticalSpareMinimum')} onChange={num('criticalSpareMinimum')} />
          <Select label={t('stockSettings.unlinked')} description={t('stockSettings.unlinkedHint')} data={classes} value={draft.unlinkedClass} allowDeselect={false}
            onChange={(v) => v && onChange({ unlinkedClass: v as StockClass })} />
        </SimpleGrid>
      </Card>

      <Card>
        <Switch label={t('stockSettings.needsApproval')} description={t('stockSettings.needsApprovalHint')} checked={draft.needsApproval} onChange={(e) => onChange({ needsApproval: e.currentTarget.checked })} />
      </Card>

      {outcome && <Alert variant="light" color="teal"><Text fz="sm">{t('stockSettings.runResult', { levels: outcome.levels, withNumbers: outcome.withNumbers })}</Text></Alert>}

      <Group justify="space-between" wrap="wrap">
        {canRecalculate
          ? (
            <Stack gap={2}>
              <Button variant="default" onClick={onRecalculate} loading={busy === 'run'} disabled={busy === 'save'}>{t('stockSettings.recalculate')}</Button>
              <Text fz="xs" c="dimmed" maw={360}>{t('stockSettings.recalculateHint')}</Text>
            </Stack>
          ) : <span />}
        <Button data-help="settings.stock.save" onClick={onSave} loading={busy === 'save'} disabled={busy === 'run'}>{t('common.save')}</Button>
      </Group>
    </Stack>
  );
}
