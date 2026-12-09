import { useEffect, useMemo, useState } from 'react';
import { Alert, Badge, Button, Card, Checkbox, Drawer, Group, Loader, Modal, Pagination, Select, SimpleGrid, Stack, Switch, Table, Text, TextInput, Textarea, Title } from '@mantine/core';
import { BarChart } from '@mantine/charts';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconDownload, IconFilterOff, IconRefresh, IconSearch, IconSparkles } from '@tabler/icons-react';
import { get, post, toQuery } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { aiOn, useAiStatus } from '@/components/aiStatus';
import { chartTheme, CHART_HIGHLIGHT } from '@/components/chartColors';
import { useChartAxes } from '@/components/chartDirection';
import { useHierarchy } from '@/components/LocationPicker';
import { useStores } from '@/components/PartPicker';
import { getSite } from '@/components/siteSwitch';
import { fmtDate, fmtMoney, fmtNumber, fmtPrice, fmtQty, notifyError, notifySuccess } from '@/components/utils';
import i18n from '@/i18n';
import {
  LIST_PAGE_SIZE, STOCK_CLASSES, STOCK_KINDS, STOCK_SORTS, activeFilters, cardFigures, changeLabel, filterOf, filterQuery, kindLabel, monthBars, oneDecimal, whyLines,
  type StockDetail, type StockExplanation, type StockFour, type StockList, type StockRow, type StockTotals,
} from './stockLevels';
import { helpFirst } from '@/help/shell/anchor';

const KIND_TONE: Record<string, string> = { Regular: 'blue', Sporadic: 'cyan', CriticalInsurance: 'red', New: 'gray', NotEnoughHistory: 'gray', SlowMoving: 'orange', Obsolete: 'orange', NoUse: 'orange' };
const CHANGE_TONE = { up: 'teal', down: 'blue', same: 'gray', stop: 'orange' } as const;
/** A kind that gives no numbers: nothing to propose, nothing to explain. */
const noNumbers = (r: { recommended: StockFour | null }) => r.recommended === null;

const fourText = (f: StockFour) => [f.min, f.reorder, f.max, f.reorderQuantity].map((n) => fmtQty(n)).join(' / ');

// ---------------------------------------------------------------- Summary cards

/** The four cards over the whole filter: stock value, stock-outs a year, excess value, and how many levels would change. */
export function SummaryCards({ totals, currency }: { totals: StockTotals; currency: string }) {
  const { t } = useTranslation();
  const c = cardFigures(totals);
  const arrow = (from: string, to: string) => t('stock.card.fromTo', { from, to });
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, lg: 4 }} spacing="sm">
      <Card withBorder p="md"><Text fz="xs" c="dimmed">{t('stock.card.value')}</Text><Text fz="xl" fw={600}>{arrow(fmtMoney(c.value.now, currency), fmtMoney(c.value.after, currency))}</Text></Card>
      <Card withBorder p="md"><Text fz="xs" c="dimmed">{t('stock.card.stockouts')}</Text><Text fz="xl" fw={600}>{arrow(oneDecimal(c.stockouts.now), oneDecimal(c.stockouts.after))}</Text></Card>
      <Card withBorder p="md"><Text fz="xs" c="dimmed">{t('stock.card.excess')}</Text><Text fz="xl" fw={600}>{fmtMoney(c.excess, currency)}</Text></Card>
      <Card withBorder p="md"><Text fz="xs" c="dimmed">{t('stock.card.toChange')}</Text><Text fz="xl" fw={600}>{fmtNumber(c.toChange)}</Text></Card>
    </SimpleGrid>
  );
}

// ---------------------------------------------------------------- Propose bar

/** Propose selected, Propose all in view and Recalculate now: all need inventory.manage, so without it nothing shows. */
export function ProposeBar({ canManage, selected, onSelected, onAll, onRecalculate, busy }: {
  canManage: boolean; selected: number; onSelected: () => void; onAll: () => void; onRecalculate: () => void; busy: boolean;
}) {
  const { t } = useTranslation();
  if (!canManage) return null;
  return (
    <Group gap="xs" wrap="wrap">
      <Button data-help="inv.levels.propose" disabled={selected === 0} onClick={onSelected}>{t('stock.proposeSelected', { count: selected })}</Button>
      <Button variant="default" onClick={onAll}>{t('stock.proposeAll')}</Button>
      <Button data-help="inv.levels.recalculate" variant="default" leftSection={<IconRefresh size={16} />} loading={busy} onClick={onRecalculate}>{t('stock.recalculate')}</Button>
    </Group>
  );
}

// ---------------------------------------------------------------- Table

/** The recommendations, one line each; the phone scrolls sideways. A line with no recommended numbers (new or too little history) says so and can't be ticked. */
export function RecommendationsTable({ rows, selected, onToggle, onToggleAll, onOpen, currency }: {
  rows: StockRow[]; selected: Set<string>; onToggle: (id: string) => void; onToggleAll: (all: boolean) => void; onOpen: (row: StockRow) => void; currency: string;
}) {
  const { t } = useTranslation();
  const pickable = rows.filter((r) => !noNumbers(r));
  const all = pickable.length > 0 && pickable.every((r) => selected.has(r.id));
  return (
    <Card data-help="inv.levels.table" p={0} withBorder>
      <Table.ScrollContainer minWidth={1100}>
        <Table verticalSpacing="xs" fz="sm" highlightOnHover>
          <Table.Thead>
            <Table.Tr>
              <Table.Th w={36}><Checkbox aria-label={t('stock.selectAll')} checked={all} indeterminate={!all && pickable.some((r) => selected.has(r.id))} disabled={pickable.length === 0} onChange={(e) => onToggleAll(e.currentTarget.checked)} /></Table.Th>
              <Table.Th>{t('stock.col.part')}</Table.Th>
              <Table.Th>{t('stock.col.store')}</Table.Th>
              <Table.Th>{t('stock.col.kind')}</Table.Th>
              <Table.Th ta="end">{t('stock.col.use')}</Table.Th>
              <Table.Th>{t('stock.col.now')}</Table.Th>
              <Table.Th>{t('stock.col.recommended')}</Table.Th>
              <Table.Th>{t('stock.col.change')}</Table.Th>
              <Table.Th ta="end">{t('stock.col.value')}</Table.Th>
              <Table.Th ta="end">{t('stock.col.stockouts')}</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((r, i) => {
              const change = changeLabel(r.current, r.recommended);
              return (
                <Table.Tr key={r.id} data-kind={r.kind} bg={selected.has(r.id) ? 'var(--mantine-primary-color-light)' : undefined} style={{ cursor: 'pointer' }} onClick={() => onOpen(r)}>
                  <Table.Td onClick={(e) => e.stopPropagation()}>
                    {!noNumbers(r) && <Checkbox aria-label={t('stock.select', { part: r.partNumber })} checked={selected.has(r.id)} onChange={() => onToggle(r.id)} />}
                  </Table.Td>
                  <Table.Td><Text {...helpFirst(i, 'inv.levels.first')} fw={600} fz="sm">{r.partNumber}</Text><Text fz="xs" c="dimmed" lineClamp={1}>{r.partName}</Text></Table.Td>
                  <Table.Td><Text fz="sm">{r.storeName}</Text><Text fz="xs" c="dimmed">{r.siteName}</Text></Table.Td>
                  <Table.Td><Badge variant="light" color={KIND_TONE[r.kind] ?? 'gray'}>{kindLabel(r.kind, t)}</Badge></Table.Td>
                  <Table.Td ta="end">{fmtQty(r.monthlyUse)}</Table.Td>
                  <Table.Td>{fourText(r.current)}</Table.Td>
                  {noNumbers(r)
                    ? <Table.Td colSpan={4}><Text fz="sm" c="dimmed">{t('stock.tooSoon')}</Text></Table.Td>
                    : <>
                      <Table.Td fw={600}>{fourText(r.recommended!)}</Table.Td>
                      <Table.Td><Badge variant="light" color={CHANGE_TONE[change]}>{t(`stock.change.${change}`)}</Badge></Table.Td>
                      <Table.Td ta="end">{t('stock.card.fromTo', { from: fmtPrice(r.valueBefore, currency), to: fmtPrice(r.valueAfter, currency) })}</Table.Td>
                      <Table.Td ta="end">{t('stock.card.fromTo', { from: oneDecimal(r.stockoutsBefore), to: oneDecimal(r.stockoutsAfter) })}</Table.Td>
                    </>}
                </Table.Tr>
              );
            })}
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={10}><Text c="dimmed" ta="center" py="md">{t('common.noRecords')}</Text></Table.Td></Table.Tr>}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

// ---------------------------------------------------------------- Detail

/** One level's trace: why the numbers are what they are, levels now against recommended, the monthly use, the delivery times, and Explain (AI, when it is on). */
export function StockDetailView({ detail, aiOn: showExplain, explanation, explaining, onExplain, currency }: {
  detail: StockDetail; aiOn: boolean; explanation: StockExplanation | null; explaining: boolean; onExplain: () => void; currency: string;
}) {
  const { t } = useTranslation();
  const axes = useChartAxes();
  const bars = monthBars(detail.months);
  const lines = whyLines(detail.why, t, currency);
  const rec = detail.recommended;
  const four: (keyof StockFour)[] = ['min', 'reorder', 'max', 'reorderQuantity'];
  return (
    <Stack gap="md">
      <Group gap="xs" wrap="wrap">
        <Badge variant="light" color={KIND_TONE[detail.kind] ?? 'gray'}>{kindLabel(detail.kind, t)}</Badge>
        <Badge variant="outline" color="gray">{t(`criticality.${detail.class}`)}</Badge>
        {detail.isCriticalSpare && <Badge variant="light" color="red">{t('stock.criticalSpare')}</Badge>}
      </Group>
      <Text fz="sm" c="dimmed">{detail.storeName} · {detail.siteName} · {t('stock.onHand', { qty: fmtQty(detail.onHand) })} · {t('stock.lastUse', { date: fmtDate(detail.lastUseOn) })}</Text>

      <Stack gap={4}>
        <Title order={5}>{t('stock.drawer.why')}</Title>
        {lines.map((l, i) => <Text key={`${detail.why[i].key}-${i}`} fz="sm">• {l}</Text>)}
      </Stack>

      <Stack gap={4}>
        <Title order={5}>{t('stock.drawer.levels')}</Title>
        {rec === null && <Text fz="sm" c="dimmed">{t('stock.tooSoon')}</Text>}
        <Table.ScrollContainer minWidth={360}>
          <Table verticalSpacing={4} fz="sm">
            <Table.Thead><Table.Tr>
              <Table.Th />{four.map((k) => <Table.Th key={k} ta="end">{t(`stock.four.${k}`)}</Table.Th>)}
            </Table.Tr></Table.Thead>
            <Table.Tbody>
              <Table.Tr><Table.Td>{t('stock.col.now')}</Table.Td>{four.map((k) => <Table.Td key={k} ta="end">{fmtQty(detail.current[k])}</Table.Td>)}</Table.Tr>
              {rec && <Table.Tr fw={600}><Table.Td>{t('stock.col.recommended')}</Table.Td>{four.map((k) => <Table.Td key={k} ta="end">{fmtQty(rec[k])}</Table.Td>)}</Table.Tr>}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
        {rec && <Text fz="xs" c="dimmed">{t('stock.drawer.valueLine', { from: fmtPrice(detail.valueBefore, currency), to: fmtPrice(detail.valueAfter, currency), out1: oneDecimal(detail.stockoutsBefore), out2: oneDecimal(detail.stockoutsAfter) })}</Text>}
      </Stack>

      <Stack gap={4}>
        <Title order={5}>{t('stock.drawer.months')}</Title>
        {bars.length === 0
          ? <Text fz="sm" c="dimmed">{t('stock.drawer.noUse')}</Text>
          : <BarChart h={180} data={bars} dataKey="label" series={[{ name: 'use', label: t('stock.col.use'), color: CHART_HIGHLIGHT }]} gridAxis="y" tickLine="none" withTooltip {...chartTheme} {...axes} />}
      </Stack>

      <Stack gap={4}>
        <Title order={5}>{t('stock.drawer.lead')}</Title>
        {detail.leadSamples.length === 0
          ? <Text fz="sm" c="dimmed">{t('stock.drawer.noLead')}</Text>
          : <Text fz="sm">{t('stock.drawer.leadSamples', { days: detail.leadSamples.map((d) => fmtQty(d)).join(' · ') })}</Text>}
      </Stack>

      {showExplain && !noNumbers(detail) && (
        <Stack gap="xs">
          <Group><Button data-help="inv.levels.explain" variant="light" color="violet" leftSection={<IconSparkles size={16} />} loading={explaining} onClick={onExplain}>{t('stock.explain')}</Button></Group>
          {explanation && (
            <Alert color="violet" variant="light" icon={<IconSparkles size={16} />}>
              <Text fz="sm">{explanation.text}</Text>
              <Text fz="xs" c="dimmed" mt={4}>{t(explanation.cached ? 'stock.explainSaved' : 'stock.explainNew')}</Text>
            </Alert>
          )}
        </Stack>
      )}
    </Stack>
  );
}

// ---------------------------------------------------------------- The screen

type Proposal = { mode: 'selected' | 'all' };

/** Stock levels › Recommendations: the filters, the four cards, the table with selection, and a drawer per level. Filters live in the address. */
export function StockRecommendations() {
  const { t } = useTranslation();
  const { me, can, terms } = useAuth();
  const qc = useQueryClient();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const [params, setParams] = useSearchParams();
  const filter = filterOf(params);
  const page = Math.max(1, Number(params.get('page')) || 1);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [open, setOpen] = useState<StockRow | null>(null);
  const [proposal, setProposal] = useState<Proposal | null>(null);
  const [note, setNote] = useState('');
  const canManage = can(P.inventoryManage);
  const filterKey = JSON.stringify(filter);

  const set = (patch: Record<string, string | null>) => setParams((prev) => {
    const next = new URLSearchParams(prev);
    for (const [k, v] of Object.entries(patch)) { if (v === null || v === '') next.delete(k); else next.set(k, v); }
    if (!('page' in patch)) next.delete('page');
    return next;
  }, { replace: true });

  const { data, isFetching } = useQuery({
    queryKey: ['stock-levels', 'list', filter, page],
    queryFn: () => get<StockList>('/stock-optimisation', { ...filterQuery(filter), page, pageSize: LIST_PAGE_SIZE }),
    placeholderData: (prev) => prev,
  });
  // Ticked rows belong to the list on screen: another filter or page starts a new selection.
  useEffect(() => setSelected(new Set()), [filterKey, page]);

  const { data: hierarchy } = useHierarchy();
  const { data: stores } = useStores();
  const storeOptions = useMemo(() => (stores ?? []).filter((s) => !filter.siteId || s.siteId === filter.siteId).map((s) => ({ value: s.id, label: s.name })), [stores, filter.siteId]);

  const invalidate = () => Promise.all([qc.invalidateQueries({ queryKey: ['stock-levels'] }), qc.invalidateQueries({ queryKey: ['stock-changes'] })]);
  const propose = useMutation({
    mutationFn: (p: Proposal) => post<{ number: string }>('/stock-level-changes', {
      ...(p.mode === 'selected' ? { recommendationIds: [...selected] } : { filter }), note: note.trim() || undefined,
    }),
    onSuccess: async (r) => { notifySuccess(t('stock.proposed', { number: r.number })); setProposal(null); setNote(''); setSelected(new Set()); await invalidate(); },
    onError: notifyError,
  });
  const recalculate = useMutation({
    mutationFn: () => post('/stock-optimisation/recalculate'),
    onSuccess: async () => { notifySuccess(t('stock.recalculated')); await invalidate(); },
    onError: notifyError,
  });

  const xlsx = `/api/stock-optimisation.xlsx${toQuery({ ...filterQuery(filter), cmxSite: getSite() ?? undefined, 'ui-culture': i18n.language === 'ar' ? 'ar' : 'en' })}`;
  const rows = data?.rows ?? [];
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / LIST_PAGE_SIZE));
  const active = activeFilters(filter);

  return (
    <Stack>
      <Text c="dimmed" fz="sm" maw={760}>{t('stock.hint')}</Text>
      <Card p="sm" withBorder>
        <Group gap="xs" align="flex-end" wrap="wrap">
          <TextInput placeholder={t('stock.searchPlaceholder')} aria-label={t('common.search')} leftSection={<IconSearch size={16} />} value={filter.search ?? ''} w={{ base: '100%', sm: 220 }}
            onChange={(e) => set({ search: e.currentTarget.value || null })} />
          <Select placeholder={terms.site} aria-label={terms.site} data={(hierarchy?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={filter.siteId} clearable searchable w={{ base: '100%', xs: 180 }}
            onChange={(v) => set({ site: v, store: null })} />
          <Select placeholder={t('stock.filter.store')} aria-label={t('stock.filter.store')} data={storeOptions} value={filter.storeId} clearable searchable w={{ base: '100%', xs: 180 }} onChange={(v) => set({ store: v })} />
          <Select placeholder={t('stock.filter.class')} aria-label={t('stock.filter.class')} data={STOCK_CLASSES.map((c) => ({ value: c, label: t(`criticality.${c}`) }))} value={filter.class} clearable w={{ base: '100%', xs: 150 }}
            onChange={(v) => set({ class: v })} />
          <Select placeholder={t('stock.filter.kind')} aria-label={t('stock.filter.kind')} data={STOCK_KINDS.map((k) => ({ value: k, label: kindLabel(k, t) }))} value={filter.kind} clearable w={{ base: '100%', xs: 190 }}
            onChange={(v) => set({ kind: v })} />
          <Select aria-label={t('stock.filter.sort')} data={STOCK_SORTS.map((s) => ({ value: s, label: t(`stock.sort.${s}`) }))} value={filter.sort} allowDeselect={false} w={{ base: '100%', xs: 220 }}
            onChange={(v) => set({ sort: v === 'excess' ? null : v })} />
          <Switch label={t('stock.filter.criticalSpare')} checked={filter.criticalSpare === true} onChange={(e) => set({ spare: e.currentTarget.checked ? '1' : null })} />
          <Switch label={t('stock.filter.changesOnly')} checked={filter.changesOnly} onChange={(e) => set({ changes: e.currentTarget.checked ? '1' : null })} />
          <Group gap={6} ms="auto">
            {active > 0 && <Button variant="default" leftSection={<IconFilterOff size={16} />} onClick={() => setParams({}, { replace: true })}>{t('common.clear')}</Button>}
            <Button component="a" href={xlsx} download variant="default" leftSection={<IconDownload size={16} />}>{t('stock.exportXlsx')}</Button>
          </Group>
        </Group>
      </Card>

      {data && <SummaryCards totals={data.totals} currency={currency} />}
      <ProposeBar canManage={canManage} selected={selected.size} onSelected={() => setProposal({ mode: 'selected' })} onAll={() => setProposal({ mode: 'all' })}
        onRecalculate={() => recalculate.mutate()} busy={recalculate.isPending} />
      {isFetching && !data && <Group justify="center" py="xl"><Loader size="sm" /></Group>}
      {data && (
        <RecommendationsTable rows={rows} selected={selected} currency={currency} onOpen={setOpen}
          onToggle={(id) => setSelected((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; })}
          onToggleAll={(all) => setSelected(all ? new Set(rows.filter((r) => !noNumbers(r)).map((r) => r.id)) : new Set())} />
      )}
      {pages > 1 && <Group justify="center"><Pagination total={pages} value={Math.min(page, pages)} onChange={(n) => set({ page: n === 1 ? null : String(n) })} /></Group>}

      <Drawer opened={open !== null} onClose={() => setOpen(null)} position="right" size="lg" title={open ? `${open.partNumber} · ${open.partName}` : ''}>
        {open && <DetailLoader key={open.stockLevelId} row={open} currency={currency} />}
      </Drawer>

      <Modal opened={proposal !== null} onClose={() => setProposal(null)} title={t('stock.proposeTitle')}>
        <Stack>
          <Text fz="sm">{proposal?.mode === 'selected' ? t('stock.proposeSelectedText', { count: selected.size }) : t('stock.proposeAllText', { count: data?.total ?? 0, change: data?.totals.toChange ?? 0 })}</Text>
          <Textarea label={t('stock.note')} value={note} maxLength={500} autosize minRows={2} onChange={(e) => setNote(e.currentTarget.value)} />
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setProposal(null)}>{t('common.cancel')}</Button>
            <Button loading={propose.isPending} onClick={() => proposal && propose.mutate(proposal)}>{t('stock.propose')}</Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  );
}

/** Loads one level's trace and asks the AI to explain it on request. A refusal (AI off, no key, over its limit) shows the server's own message. */
function DetailLoader({ row, currency }: { row: StockRow; currency: string }) {
  const { data: status } = useAiStatus();
  const [explanation, setExplanation] = useState<StockExplanation | null>(null);
  const { data, isFetching } = useQuery({ queryKey: ['stock-levels', 'detail', row.stockLevelId], queryFn: () => get<StockDetail>(`/stock-optimisation/${row.stockLevelId}`) });
  const explain = useMutation({
    mutationFn: () => post<StockExplanation>(`/stock-optimisation/${row.stockLevelId}/explain`),
    onSuccess: setExplanation,
    onError: notifyError,
  });
  if (!data) return isFetching ? <Group justify="center" py="xl"><Loader size="sm" /></Group> : null;
  return <StockDetailView detail={data} aiOn={aiOn(status)} explanation={explanation} explaining={explain.isPending} onExplain={() => explain.mutate()} currency={currency} />;
}
