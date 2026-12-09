import { useEffect, useState } from 'react';
import { Alert, Button, Card, Group, NumberInput, Loader, ScrollArea, Select, SimpleGrid, Stack, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError, get, post, put } from '@/api/client';
import type { Criticality, HealthRunResult, HealthSaveResult, HealthSettingsDoc } from '@/api/types';
import { criticalityTone, toneMantine } from '@/components/tones';
import { notifyError, notifySuccess } from '@/components/utils';
import { CONTRIBUTOR_KEYS } from '@/pages/assets/health';
import { DEFAULT_MRR_PERCENT, DEFAULT_WEIGHTS, MATRIX_LEVELS, canSave, defaultMatrix, matrixIndex, seedDraft, validateWeights } from './healthSettings';

export type HealthDraft = { weights: (number | '')[]; matrix: Criticality[]; mrrFlagPercent: number | '' };
const BLANK: HealthDraft = { weights: [...DEFAULT_WEIGHTS], matrix: defaultMatrix(), mrrFlagPercent: DEFAULT_MRR_PERCENT };
const SCALE = [1, 2, 3, 4, 5];

/** What a save or a recalculation did, in words (the save stands even when another recalculation held the lock). */
type Outcome = { kind: 'saved'; result: HealthSaveResult } | { kind: 'recalculated'; result: HealthRunResult };

/** Settings > Asset health (0.37.0): the weight of each contributor, the criticality matrix and the replace-or-repair threshold. Needs settings.manage (the tab is only shown then). */
export function HealthSettings() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: doc, isError, error, refetch } = useQuery({ queryKey: ['health-settings'], queryFn: () => get<HealthSettingsDoc>('/settings/health') });
  const [draft, setDraft] = useState<HealthDraft>(BLANK);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState<'save' | 'run' | null>(null);
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [seeded, setSeeded] = useState(false);
  // Seeded once from the server; a later refetch (window focus, after a save) leaves unsaved edits alone.
  useEffect(() => { const first = seedDraft(seeded, doc); if (first) { setSeeded(true); setDraft(first); } }, [doc, seeded]);

  const refreshReaders = () => Promise.all([
    qc.invalidateQueries({ queryKey: ['health-settings'] }), qc.invalidateQueries({ queryKey: ['asset-health'] }), qc.invalidateQueries({ queryKey: ['asset'] }), qc.invalidateQueries({ queryKey: ['assets'] }),
  ]);
  const save = async () => {
    if (!canSave(seeded, busy)) return;
    const weightError = validateWeights(draft.weights);
    const mrr = draft.mrrFlagPercent;
    const mrrError = typeof mrr !== 'number' || !Number.isInteger(mrr) || mrr < 1 || mrr > 500 ? t('healthSettings.errMrr') : null;
    if (weightError || mrrError) { setErrors({ ...(weightError ? { weights: t(weightError) } : {}), ...(mrrError ? { mrrFlagPercent: mrrError } : {}) }); return; }
    setErrors({}); setBusy('save');
    try {
      const result = await put<HealthSaveResult>('/settings/health', { weights: draft.weights, matrix: draft.matrix, mrrFlagPercent: mrr });
      setOutcome({ kind: 'saved', result });
      notifySuccess(result.recalculated ? t('common.saved') : t('healthSettings.savedCatchUp'));
      await refreshReaders();
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fieldErrors).length) setErrors(e.fieldErrors); else notifyError(e);
    } finally { setBusy(null); }
  };
  const recalculate = async () => {
    setBusy('run');
    try {
      const result = await post<HealthRunResult>('/asset-health/recalculate');
      setOutcome({ kind: 'recalculated', result });
      notifySuccess(t('healthSettings.recalculated'));
      await refreshReaders();
    } catch (e) { notifyError(e); } // a run already going answers 409 with its own message
    finally { setBusy(null); }
  };
  if (isError && !seeded) return <Alert color="red" variant="light" role="alert"><Group justify="space-between"><Text fz="sm">{error instanceof Error ? error.message : t('healthSettings.loadFailed')}</Text><Button size="xs" variant="default" onClick={() => void refetch()}>{t('healthSettings.retry')}</Button></Group></Alert>;
  if (!seeded) return <Group justify="center" p="xl"><Loader size="sm" aria-label={t('healthSettings.loading')} /></Group>;
  return <HealthSettingsView draft={draft} errors={errors} busy={busy} outcome={outcome} onChange={(patch) => { setDraft((d) => ({ ...d, ...patch })); setErrors({}); }} onSave={save} onRecalculate={recalculate} />;
}

/** The page as it reads. A blank number field is '' while it is being retyped. */
export function HealthSettingsView({ draft, errors, busy, outcome, onChange, onSave, onRecalculate }: {
  draft: HealthDraft; errors: Record<string, string>; busy: 'save' | 'run' | null; outcome: Outcome | null; onChange: (patch: Partial<HealthDraft>) => void; onSave: () => void; onRecalculate: () => void;
}) {
  const { t } = useTranslation();
  const levels = MATRIX_LEVELS.map((v) => ({ value: v, label: t(`criticality.${v}`) }));
  const setWeight = (i: number, v: number | string) => onChange({ weights: draft.weights.map((w, j) => (j === i ? (v === '' ? '' : Number(v)) : w)) });
  const setCell = (consequence: number, likelihood: number, level: string | null) => {
    if (!level) return;
    onChange({ matrix: draft.matrix.map((m, i) => (i === matrixIndex(consequence, likelihood) ? (level as Criticality) : m)) });
  };
  return (
    <Stack gap="lg" maw={920}>
      <Text fz="sm" c="dimmed">{t('healthSettings.intro')}</Text>

      <Card data-help="settings.health.weights">
        <Title order={5}>{t('healthSettings.weightsTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="md">{t('healthSettings.weightsHint')}</Text>
        <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md">
          {CONTRIBUTOR_KEYS.map((key, i) => (
            <NumberInput key={key} label={t(`healthTab.contributorName.${key}`)} description={t(`healthSettings.measures.${key}`)} value={draft.weights[i]} min={0} max={10} allowDecimal={false} clampBehavior="strict"
              onChange={(v) => setWeight(i, v)} />
          ))}
        </SimpleGrid>
        {errors.weights && <Text fz="sm" c="red" mt="xs" role="alert">{errors.weights}</Text>}
      </Card>

      <Card data-help="settings.health.matrix">
        <Group justify="space-between" align="flex-start" wrap="wrap" mb="xs">
          <div>
            <Title order={5}>{t('healthSettings.matrixTitle')}</Title>
            <Text fz="sm" c="dimmed" maw={560}>{t('healthSettings.matrixHint')}</Text>
          </div>
          <Button variant="default" onClick={() => onChange({ matrix: defaultMatrix() })}>{t('healthSettings.resetMatrix')}</Button>
        </Group>
        <ScrollArea type="auto">
          <div style={{ display: 'grid', gridTemplateColumns: 'auto repeat(5, minmax(108px, 1fr))', gap: 6, alignItems: 'center', minWidth: 640 }}>
            {[5, 4, 3, 2, 1].map((likelihood) => [
              <Stack key={`l${likelihood}`} gap={0} pe="xs">
                <Text fz="xs" fw={600}>{likelihood}</Text>
                <Text fz="xs" c="dimmed" lh={1.2}>{t(`assetHealth.likelihoodShort.${likelihood}`)}</Text>
              </Stack>,
              ...SCALE.map((consequence) => {
                const level = draft.matrix[matrixIndex(consequence, likelihood)];
                return (
                  <Select key={`${consequence}-${likelihood}`} size="xs" data={levels} value={level} allowDeselect={false} aria-label={t('healthSettings.cellLabel', { consequence, likelihood })}
                    onChange={(v) => setCell(consequence, likelihood, v)}
                    styles={{ input: { borderColor: `var(--mantine-color-${toneMantine(criticalityTone(level))}-6)`, background: `var(--mantine-color-${toneMantine(criticalityTone(level))}-light)` } }} />
                );
              }),
            ])}
            <div />
            {SCALE.map((consequence) => (
              <Stack key={`c${consequence}`} gap={0} align="center">
                <Text fz="xs" fw={600}>{consequence}</Text>
                <Text fz="xs" c="dimmed" ta="center" lh={1.2}>{t(`healthTab.consequence.${consequence}`)}</Text>
              </Stack>
            ))}
          </div>
        </ScrollArea>
        <Group justify="space-between" mt="xs" wrap="nowrap">
          <Text fz="xs" c="dimmed">{t('assetHealth.axisLikelihood')}</Text>
          <Text fz="xs" c="dimmed">{t('assetHealth.axisConsequence')}</Text>
        </Group>
        {errors.matrix && <Text fz="sm" c="red" mt="xs" role="alert">{errors.matrix}</Text>}
      </Card>

      <Card>
        <Title order={5}>{t('healthSettings.mrrTitle')}</Title>
        <NumberInput mt="sm" maw={260} label={t('healthSettings.mrrLabel')} description={t('healthSettings.mrrHint')} value={draft.mrrFlagPercent} min={1} max={500} allowDecimal={false} suffix="%"
          error={errors.mrrFlagPercent} onChange={(v) => onChange({ mrrFlagPercent: v === '' ? '' : Number(v) })} />
      </Card>

      {outcome && (
        <Alert variant="light" color={outcome.kind === 'saved' && !outcome.result.recalculated ? 'yellow' : 'teal'}>
          {outcome.kind === 'recalculated' ? t('healthSettings.runResult', { scored: outcome.result.scored, assets: outcome.result.assets })
            : (
              <Stack gap={2}>
                <Text fz="sm">{t('healthSettings.relevelled', { count: outcome.result.relevelled })}</Text>
                <Text fz="sm">{outcome.result.recalculated ? t('healthSettings.runResult', { scored: outcome.result.recalculated.scored, assets: outcome.result.recalculated.assets }) : t('healthSettings.catchUp')}</Text>
              </Stack>
            )}
        </Alert>
      )}

      <Group justify="space-between" wrap="wrap">
        <Stack gap={2}>
          <Button variant="default" onClick={onRecalculate} loading={busy === 'run'} disabled={busy === 'save'}>{t('healthSettings.recalculate')}</Button>
          <Text fz="xs" c="dimmed" maw={360}>{t('healthSettings.recalculateHint')}</Text>
        </Stack>
        <Button data-help="settings.health.save" onClick={onSave} loading={busy === 'save'} disabled={busy === 'run'}>{t('common.save')}</Button>
      </Group>
    </Stack>
  );
}
