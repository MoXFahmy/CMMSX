import { useState } from 'react';
import { ActionIcon, Anchor, Alert, Badge, Button, Card, Group, Modal, NumberInput, Select, SimpleGrid, Stack, Table, Text, TextInput, Title } from '@mantine/core';
import { LineChart } from '@mantine/charts';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import dayjs from 'dayjs';
import { IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { AssetDetail, AssetHealthDetail, AssetHealthResponse, AssetLinkItem, AssetLinkKind, AssetLinks, Criticality, HealthContributor, HealthRatings } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { AssetPicker } from '@/components/AssetPicker';
import { CriticalityBadge } from '@/components/Badges';
import { chartSeries, chartTheme } from '@/components/chartColors';
import { useChartAxes } from '@/components/chartDirection';
import { confirmDelete } from '@/components/confirm';
import { fmtDate, fmtNumber, fmtPrice, handleFormError, notifyError, notifySuccess } from '@/components/utils';
import { bandTone, barPercent, factsText, missingQueues, parseOptionalNumber, riskTone, sortContributors, trendPoints } from './health';
import { queueLink } from './heatmap';

const AXES = ['safety', 'production', 'cost', 'environment'] as const;
const SCALE = ['1', '2', '3', '4', '5'] as const;
const KINDS: AssetLinkKind[] = ['Feeds', 'Drives', 'BacksUp'];

type AssessState = Record<(typeof AXES)[number] | 'likelihood', string | null>;
const toState = (r: HealthRatings): AssessState => ({
  safety: r.safety?.toString() ?? null, production: r.production?.toString() ?? null, cost: r.cost?.toString() ?? null, environment: r.environment?.toString() ?? null, likelihood: r.likelihood?.toString() ?? null,
});
const toBody = (s: AssessState) => ({
  safety: s.safety ? Number(s.safety) : null, production: s.production ? Number(s.production) : null, cost: s.cost ? Number(s.cost) : null,
  environment: s.environment ? Number(s.environment) : null, likelihood: s.likelihood ? Number(s.likelihood) : null,
});

/** The Health tab of an asset (0.37.0): its score and what makes it up, its criticality assessment, its relationships and what stops with it. */
export function AssetHealth({ asset }: { asset: AssetDetail }) {
  const { me, can } = useAuth();
  const { data: health } = useQuery({ queryKey: ['asset-health', asset.id], queryFn: () => get<AssetHealthResponse>(`/assets/${asset.id}/health`) });
  const { data: links } = useQuery({ queryKey: ['asset-links', asset.id], queryFn: () => get<AssetLinks>(`/assets/${asset.id}/links`) });
  if (!health) return null;
  const scored = asset.status !== 'Disposed' && !(asset.partId && !asset.parentAssetId);
  return (
    // Keyed on the asset: the assessment and input forms hold their own state, which must not carry over when the page moves from one asset to another.
    <HealthView key={asset.id} assetId={asset.id} health={health} links={links} canEdit={can(P.assetsEdit)} scored={scored} currency={me?.tenant.settings.currency ?? 'USD'}
      criticality={asset.criticality} assessed={!!asset.assessed}
      ratings={{ safety: asset.safetyConsequence ?? null, production: asset.productionConsequence ?? null, cost: asset.costConsequence ?? null, environment: asset.environmentConsequence ?? null, likelihood: asset.failureLikelihood ?? null }}
      replacementCost={asset.replacementCost ?? null} ageAdjustYears={asset.ageAdjustYears ?? null} />
  );
}

export type HealthViewProps = {
  assetId: string; health: AssetHealthResponse; links?: AssetLinks; canEdit: boolean; scored: boolean; currency?: string;
  criticality: Criticality; assessed: boolean; ratings: HealthRatings; replacementCost: number | null; ageAdjustYears: number | null;
};

export function HealthView({ assetId, health, links, canEdit, scored, currency = 'USD', criticality, assessed, ratings, replacementCost, ageAdjustYears }: HealthViewProps) {
  const detail = health.asOf === null ? null : (health as AssetHealthDetail);
  return (
    <Stack>
      {detail ? <ScoreCard d={detail} /> : <NotCalculated assetId={assetId} canEdit={canEdit} scored={scored} />}
      {detail && <ContributorsCard d={detail} currency={currency} />}
      {detail && <TrendCard d={detail} />}
      <AssessmentCard assetId={assetId} canEdit={canEdit} criticality={detail?.assessment.criticality ?? criticality} assessed={detail?.assessment.assessed ?? assessed}
        ratings={detail?.assessment ?? ratings} consequence={detail?.consequence ?? null} />
      {canEdit && <InputsCard assetId={assetId} replacementCost={replacementCost} ageAdjustYears={ageAdjustYears} />}
      <RelationshipsCard assetId={assetId} links={links} canEdit={canEdit} />
      <StopsCard links={links} />
    </Stack>
  );
}

function NotCalculated({ assetId, canEdit, scored }: { assetId: string; canEdit: boolean; scored: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [busy, setBusy] = useState(false);
  const calculate = async () => {
    setBusy(true);
    try {
      await post(`/assets/${assetId}/health/refresh`);
      notifySuccess(t('healthTab.calculated'));
      await qc.invalidateQueries({ queryKey: ['asset-health', assetId] });
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Card>
      <Stack gap="xs" align="flex-start">
        <Title order={4}>{t('healthTab.notCalculated')}</Title>
        <Text fz="sm" c="dimmed">{scored ? t('healthTab.notCalculatedHint') : t('healthTab.notScoredHint')}</Text>
        {scored && canEdit && <Button data-help="asset.health.calculate" onClick={calculate} loading={busy}>{t('healthTab.calculateNow')}</Button>}
      </Stack>
    </Card>
  );
}

function ScoreCard({ d }: { d: AssetHealthDetail }) {
  const { t } = useTranslation();
  const tone = bandTone(d.band);
  return (
    <Card data-help="asset.health.score">
      <Group align="flex-start" gap="xl" wrap="wrap">
        <Stack gap={4}>
          <Text fz="xs" c="dimmed">{t('healthTab.score')}</Text>
          {d.health === null ? <Text fz="lg" fw={600}>{t('healthTab.noScore')}</Text> : (
            <Group gap="sm" align="baseline">
              <Text fz={56} fw={700} lh={1} c={`${tone}.7`}>{d.health}</Text>
              {d.band && <Badge color={tone} variant="light" size="lg">{t(`healthTab.band.${d.band}`)}</Badge>}
            </Group>
          )}
          <Text fz="xs" c="dimmed">{t('healthTab.asOf', { date: fmtDate(d.asOf) })}</Text>
          {d.health === null && <Text fz="sm" c="dimmed" maw={360}>{t('healthTab.noScoreHint')}</Text>}
        </Stack>
        <Stack gap={4}>
          <Text fz="xs" c="dimmed">{t('healthTab.riskLabel')}</Text>
          {d.risk === null || !d.riskBand ? <Text fz="sm">{t('healthTab.noRisk')}</Text> : (
            <>
              <Group gap="sm" align="baseline">
                <Text fz={32} fw={700} lh={1}>{d.risk}</Text>
                <Badge color={riskTone(d.riskBand)} variant="light" size="lg">{t(`healthTab.riskBand.${d.riskBand}`)}</Badge>
              </Group>
              <Text fz="xs" c="dimmed">{t('healthTab.riskCell', { consequence: d.consequence, likelihood: d.likelihood ?? '—' })}</Text>
            </>
          )}
          <Text fz="xs" c="dimmed">{d.consequenceSource === 'assessment' ? t('healthTab.consequenceFromAssessment') : t('healthTab.consequenceFromLevel')}</Text>
        </Stack>
        <Stack gap={4}>
          {d.endOfLife && <Text fz="sm">{t('healthTab.endOfLife', { date: fmtDate(d.endOfLife) })}</Text>}
          {d.mrr != null && <Text fz="sm">{t('healthTab.mrr', { percent: fmtNumber(d.mrr) })}</Text>}
          {/* The ratio fell back to the purchase price (spec: the page says "purchase price used"). */}
          {d.mrr != null && d.mrrSource === 'purchase' && <Text fz="xs" c="dimmed">{t('healthTab.mrrPurchase')}</Text>}
          {d.mrrFlag && <Badge color="orange" variant="light">{t('healthTab.mrrFlag')}</Badge>}
        </Stack>
      </Group>
    </Card>
  );
}

function ContributorsCard({ d, currency }: { d: AssetHealthDetail; currency: string }) {
  const { t } = useTranslation();
  const rows = sortContributors(d.contributors);
  const most = Math.max(0.0001, ...rows.map((r) => r.pointsLost));
  return (
    <Card p={0}>
      <Title order={5} p="md" pb="xs">{t('healthTab.contributors')}</Title>
      <Table.ScrollContainer minWidth={640}>
        <Table verticalSpacing="xs" fz="sm">
          <Table.Thead><Table.Tr>
            <Table.Th>{t('healthTab.colContributor')}</Table.Th><Table.Th>{t('healthTab.colFacts')}</Table.Th><Table.Th ta="end">{t('healthTab.colScore')}</Table.Th>
            <Table.Th ta="end">{t('healthTab.colWeight')}</Table.Th><Table.Th miw={160}>{t('healthTab.colLost')}</Table.Th>
          </Table.Tr></Table.Thead>
          <Table.Tbody>
            {rows.map((r) => <ContributorRow key={r.key} r={r} most={most} />)}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {d.money && <Text fz="xs" c="dimmed" p="md" pt="xs">{t('healthTab.costMoney', { c1: fmtPrice(d.money.c1, currency, 0), c0: fmtPrice(d.money.c0, currency, 0) })}</Text>}
    </Card>
  );
}

function ContributorRow({ r, most }: { r: HealthContributor; most: number }) {
  const { t } = useTranslation();
  const missing = r.score === null;
  return (
    <Table.Tr>
      <Table.Td fw={500}>{t(`healthTab.contributorName.${r.key}`)}</Table.Td>
      <Table.Td>
        {missing ? (
          <>
            <Text fz="sm" c="dimmed">{t('healthTab.noScore')}</Text>
            <Text fz="xs" c="dimmed">{t(`healthTab.missing.${r.key}`)}</Text>
            {/* R20: a missing input that a data-quality queue lists links to that queue. */}
            {missingQueues(r.key, r.facts).map((q) => <Anchor key={q} component={Link} to={queueLink(q)} fz="xs" display="block">{t(`assetHealth.queue.${q}`)}</Anchor>)}
          </>
        ) : factsText(r.key, r.facts, t)}
      </Table.Td>
      <Table.Td ta="end">{missing ? '—' : r.score}</Table.Td>
      <Table.Td ta="end">{r.weight}</Table.Td>
      <Table.Td>
        <Group gap="xs" wrap="nowrap">
          <div role="presentation" style={{ flex: 1, height: 8, borderRadius: 4, background: 'var(--cmx-line)', overflow: 'hidden' }}>
            <div style={{ width: `${barPercent(r.pointsLost, most)}%`, height: '100%', background: 'var(--cmx-chart-1)', insetInlineStart: 0 }} />
          </div>
          <Text fz="sm" w={36} ta="end">{fmtNumber(Math.round(r.pointsLost * 10) / 10)}</Text>
        </Group>
      </Table.Td>
    </Table.Tr>
  );
}

function TrendCard({ d }: { d: AssetHealthDetail }) {
  const { t } = useTranslation();
  const axes = useChartAxes({ yAxisProps: { domain: [0, 100] } });
  const { rows, hasLine } = trendPoints(d.trend);
  const data = rows.map((p) => ({ day: dayjs(p.day).format('DD MMM YYYY'), health: p.health }));
  return (
    <Card>
      <Title order={5} mb="xs">{t('healthTab.trendTitle')}</Title>
      {!hasLine ? <Text fz="sm" c="dimmed">{t('healthTab.noTrend')}</Text> : (
        <LineChart h={220} data={data} dataKey="day" {...axes} {...chartTheme} withDots={false} connectNulls={false} curveType="linear" tickLine="x"
          series={[{ name: 'health', label: t('healthTab.score'), color: chartSeries(1)[0] }]} valueFormatter={(v) => fmtNumber(v)} />
      )}
    </Card>
  );
}

function AssessmentCard({ assetId, canEdit, criticality, assessed, ratings, consequence }: {
  assetId: string; canEdit: boolean; criticality: Criticality; assessed: boolean; ratings: HealthRatings; consequence: number | null;
}) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [state, setState] = useState<AssessState>(toState(ratings));
  // R18: the level shown is the one the server answers with; it is never worked out here.
  const [level, setLevel] = useState<{ criticality: Criticality; assessed: boolean; consequence: number | null }>({ criticality, assessed, consequence });
  const [busy, setBusy] = useState(false);
  const save = async (next: AssessState, message: string) => {
    setBusy(true);
    try {
      const r = await put<{ criticality: Criticality; assessed: boolean; consequence: number }>(`/assets/${assetId}/criticality`, toBody(next));
      setState(next);
      setLevel({ criticality: r.criticality, assessed: r.assessed, consequence: r.consequence });
      notifySuccess(message);
      await Promise.all([qc.invalidateQueries({ queryKey: ['asset', assetId] }), qc.invalidateQueries({ queryKey: ['asset-health', assetId] })]);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  const clear: AssessState = { safety: null, production: null, cost: null, environment: null, likelihood: null };
  const consequenceOptions = SCALE.map((n) => ({ value: n, label: `${n} · ${t(`healthTab.consequence.${n}`)}` }));
  const likelihoodOptions = SCALE.map((n) => ({ value: n, label: `${n} · ${t(`healthTab.likelihoodScale.${n}`)}` }));
  const rating = (v: string | null, options: { value: string; label: string }[]) => options.find((o) => o.value === v)?.label ?? t('healthTab.notRated');
  return (
    <Card>
      <Title order={5}>{t('healthTab.assessmentTitle')}</Title>
      <Text fz="sm" c="dimmed" mb="md">{t('healthTab.assessmentHint')}</Text>
      <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md">
        {AXES.map((axis) => canEdit ? (
          <Select key={axis} label={t(`healthTab.axis.${axis}`)} description={t(`healthTab.axisHelp.${axis}`)} data={consequenceOptions} value={state[axis]} clearable
            placeholder={t('healthTab.notRated')} onChange={(v) => setState({ ...state, [axis]: v })} allowDeselect />
        ) : (
          <Stack key={axis} gap={2}><Text fz="xs" c="dimmed">{t(`healthTab.axis.${axis}`)}</Text><Text fz="sm" fw={500}>{rating(state[axis], consequenceOptions)}</Text></Stack>
        ))}
        {canEdit ? (
          <Select label={t('healthTab.likelihood')} description={t('healthTab.likelihoodHelp')} data={likelihoodOptions} value={state.likelihood} clearable
            placeholder={t('healthTab.notRated')} onChange={(v) => setState({ ...state, likelihood: v })} allowDeselect />
        ) : (
          <Stack gap={2}><Text fz="xs" c="dimmed">{t('healthTab.likelihood')}</Text><Text fz="sm" fw={500}>{rating(state.likelihood, likelihoodOptions)}</Text></Stack>
        )}
      </SimpleGrid>
      <Group mt="md" justify="space-between" wrap="wrap">
        <Group gap="xs">
          <Text fz="sm" c="dimmed">{t('healthTab.level')}</Text>
          <CriticalityBadge value={level.criticality} />
          <Text fz="xs" c="dimmed">{level.assessed ? t('healthTab.levelAssessed') : t('healthTab.levelByHand')}</Text>
          {level.consequence !== null && <Text fz="xs" c="dimmed">· {t('healthTab.levelConsequence', { count: level.consequence })}</Text>}
        </Group>
        {canEdit && (
          <Group gap="xs">
            <Button variant="default" onClick={() => save(clear, t('healthTab.assessmentCleared'))} disabled={busy}>{t('healthTab.clearAssessment')}</Button>
            <Button onClick={() => save(state, t('healthTab.assessmentSaved'))} loading={busy}>{t('healthTab.saveAssessment')}</Button>
          </Group>
        )}
      </Group>
    </Card>
  );
}

function InputsCard({ assetId, replacementCost, ageAdjustYears }: { assetId: string; replacementCost: number | null; ageAdjustYears: number | null }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [cost, setCost] = useState<number | string>(replacementCost ?? '');
  const [adjust, setAdjust] = useState<number | string>(ageAdjustYears ?? '');
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<{ cost?: string; adjust?: string }>({});
  const save = async () => {
    const c = parseOptionalNumber(cost), a = parseOptionalNumber(adjust);
    // A half-typed value (a lone "-") is refused, never saved as "none".
    if (c === undefined || a === undefined) { setErrors({ cost: c === undefined ? t('healthTab.invalidNumber') : undefined, adjust: a === undefined ? t('healthTab.invalidNumber') : undefined }); return; }
    setErrors({});
    setBusy(true);
    try {
      await put(`/assets/${assetId}/health-inputs`, { replacementCost: c, ageAdjustYears: a });
      notifySuccess(t('healthTab.inputsSaved'));
      await Promise.all([qc.invalidateQueries({ queryKey: ['asset', assetId] }), qc.invalidateQueries({ queryKey: ['asset-health', assetId] })]);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-help="asset.health.inputs">
      <Title order={5} mb="md">{t('healthTab.inputsTitle')}</Title>
      <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md">
        <NumberInput label={t('healthTab.replacementCost')} description={t('healthTab.replacementHelp')} value={cost} onChange={setCost} error={errors.cost} min={0} decimalScale={2} thousandSeparator="," />
        <NumberInput label={t('healthTab.ageAdjust')} description={t('healthTab.ageAdjustHelp')} value={adjust} onChange={setAdjust} error={errors.adjust} min={-50} max={50} decimalScale={2} />
      </SimpleGrid>
      <Group mt="md" justify="flex-end"><Button onClick={save} loading={busy}>{t('healthTab.saveInputs')}</Button></Group>
    </Card>
  );
}

const GROUPS: { title: string; lists: { key: keyof Omit<AssetLinks, 'stops'>; label: string }[] }[] = [
  { title: 'healthTab.groupFeeds', lists: [{ key: 'feeds', label: 'healthTab.feeds' }, { key: 'fedBy', label: 'healthTab.fedBy' }] },
  { title: 'healthTab.groupDrives', lists: [{ key: 'drives', label: 'healthTab.drives' }, { key: 'drivenBy', label: 'healthTab.drivenBy' }] },
  { title: 'healthTab.groupBackup', lists: [{ key: 'backsUp', label: 'healthTab.backsUp' }, { key: 'backedUpBy', label: 'healthTab.backedUpBy' }] },
];

function RelationshipsCard({ assetId, links, canEdit }: { assetId: string; links?: AssetLinks; canEdit: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [adding, setAdding] = useState(false);
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: ['asset-links', assetId] }), qc.invalidateQueries({ queryKey: ['asset-health', assetId] })]);
  const remove = (l: AssetLinkItem) => confirmDelete(`${l.assetNumber} · ${l.name}`, async () => {
    try { await del(`/asset-links/${l.linkId}`); notifySuccess(t('healthTab.linkRemoved')); await refresh(); } catch (e) { notifyError(e); }
  });
  const any = links ? GROUPS.some((g) => g.lists.some((l) => links[l.key].length > 0)) : false;
  return (
    <Card>
      <Group justify="space-between" mb="xs">
        <Title order={5}>{t('healthTab.relationships')}</Title>
        {canEdit && <Button size="xs" leftSection={<IconPlus size={14} />} onClick={() => setAdding(true)}>{t('healthTab.addLink')}</Button>}
      </Group>
      {links && !any && <Text fz="sm" c="dimmed">{t('healthTab.noLinks')}</Text>}
      {links && any && (
        <Stack gap="md">
          {GROUPS.map((g) => g.lists.some((l) => links[l.key].length > 0) && (
            <Stack key={g.title} gap={6}>
              <Text fw={600} fz="sm">{t(g.title)}</Text>
              {g.lists.map((l) => links[l.key].length > 0 && (
                <Stack key={l.key} gap={4}>
                  <Text fz="xs" c="dimmed">{t(l.label)}</Text>
                  {links[l.key].map((item) => (
                    <Group key={item.linkId} justify="space-between" wrap="nowrap">
                      <div>
                        <Anchor component={Link} to={`/assets/${item.assetId}`} fz="sm">{item.assetNumber} · {item.name}</Anchor>
                        {item.note && <Text fz="xs" c="dimmed">{item.note}</Text>}
                      </div>
                      {canEdit && <ActionIcon variant="subtle" color="red" aria-label={t('healthTab.removeLink')} onClick={() => remove(item)}><IconTrash size={16} /></ActionIcon>}
                    </Group>
                  ))}
                </Stack>
              ))}
            </Stack>
          ))}
        </Stack>
      )}
      {adding && <AddLinkModal assetId={assetId} onClose={() => setAdding(false)} onAdded={refresh} />}
    </Card>
  );
}

function AddLinkModal({ assetId, onClose, onAdded }: { assetId: string; onClose: () => void; onAdded: () => Promise<unknown> }) {
  const { t } = useTranslation();
  const form = useForm({ initialValues: { toAssetId: null as string | null, kind: 'Feeds' as string | null, note: '' } });
  const submit = form.onSubmit(async (v) => {
    try {
      await post(`/assets/${assetId}/links`, { toAssetId: v.toAssetId, kind: v.kind, note: v.note.trim() || null });
      notifySuccess(t('healthTab.linkAdded'));
      await onAdded();
      onClose();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened onClose={onClose} title={t('healthTab.addLinkTitle')}>
      <form onSubmit={submit}>
        <Stack>
          <AssetPicker label={t('healthTab.linkAsset')} value={form.values.toAssetId} onChange={(v) => form.setFieldValue('toAssetId', v)} excludeId={assetId} error={form.errors.toAssetId} />
          <Select label={t('healthTab.linkKind')} data={KINDS.map((k) => ({ value: k, label: t(`healthTab.kind.${k}`) }))} allowDeselect={false} {...form.getInputProps('kind')} />
          <TextInput label={t('healthTab.linkNote')} maxLength={200} {...form.getInputProps('note')} />
          <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button type="submit" loading={form.submitting} disabled={!form.values.toAssetId}>{t('healthTab.addLink')}</Button></Group>
        </Stack>
      </form>
    </Modal>
  );
}

function StopsCard({ links }: { links?: AssetLinks }) {
  const { t } = useTranslation();
  if (!links) return null;
  // A backup only matters for an asset that feeds or drives something; otherwise there was nothing to stop.
  const backedUp = links.backedUpBy.some((b) => b.status !== 'Disposed') && links.feeds.length + links.drives.length > 0;
  return (
    <Card>
      <Title order={5}>{t('healthTab.whatStops')}</Title>
      <Text fz="sm" c="dimmed" mb="xs">{t('healthTab.whatStopsHint')}</Text>
      {links.stops.length === 0 ? (
        <Alert variant="light" color={backedUp ? 'teal' : 'gray'}>{backedUp ? t('healthTab.hasBackup') : t('healthTab.nothingStops')}</Alert>
      ) : (
        <Stack gap={4}>
          {links.stops.map((s) => (
            <Group key={s.assetId} gap="sm" wrap="nowrap" style={{ paddingInlineStart: (s.depth - 1) * 16 }}>
              <Anchor component={Link} to={`/assets/${s.assetId}`} fz="sm">{s.assetNumber} · {s.name}</Anchor>
              <Badge size="xs" variant="default">{t('healthTab.stopDepth', { depth: s.depth })}</Badge>
              <Badge size="xs" variant="light" color="gray">{t('healthTab.stopConsequence', { count: s.consequence })}</Badge>
            </Group>
          ))}
        </Stack>
      )}
    </Card>
  );
}
