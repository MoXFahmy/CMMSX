import { useState } from 'react';
import { Button, Group, Modal, MultiSelect, NumberInput, SegmentedControl, Select, Stack, Text, TextInput } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { ReportDef, ReportResult } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { useHierarchy } from '@/components/LocationPicker';
import { WO_TABS, WO_VIEWS } from '@/components/list/apiQueries';
import { CARD_INFO, canUseCard, HOME_CARD_TYPES, type HomeCardType } from '@/pages/home/cards';
import { MAX_KPIS, MONTH_CHOICES, type KpiDef } from '@/pages/reports/kpiTrend';
import { PRESETS } from '@/pages/reports/presets';
import { ReportColumnPicker } from '@/pages/reports/ReportColumnPicker';
import { listSavedReports, paramsFromChoices, type ReportChoices } from '@/pages/reports/savedReports';
import { MAX_LABEL, MAX_TITLE, queryParam, REPORT_VIEWS, validateWidget, withQueryParam, type ReportView, type WidgetView } from './dashboards';

/** The cards a widget can show: every home card but the shortcuts (the role's own tiles) and the dashboard card. */
const WIDGET_CARDS = HOME_CARD_TYPES.filter((c) => c !== 'shortcuts' && c !== 'dashboard');

function SiteSelect({ value, onChange }: { value: string | null | undefined; onChange: (v: string | null) => void }) {
  const { t } = useTranslation();
  const { data: h } = useHierarchy();
  return <Select label={t('dashboards.form.site')} placeholder={t('common.all')} clearable value={value ?? null} onChange={onChange} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} />;
}

const viewData = (t: (k: string) => string) => REPORT_VIEWS.map((v) => ({ value: v, label: t(`dashboards.views.${v}`) }));

function CardFields({ w, set }: { w: WidgetView; set: (p: Partial<WidgetView>) => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  // Building a board with "My work" needs no technician record: each viewer sees their own.
  const usable = WIDGET_CARDS.filter((c) => canUseCard({ type: c }, can, { employeeId: 'any' }));
  return <Select label={t('dashboards.form.card')} required searchable data={usable.map((c) => ({ value: c, label: t(`home.cards.${c}`) }))} value={w.cardType ?? null}
    onChange={(v) => set({ cardType: v as HomeCardType | null })} description={w.cardType && CARD_INFO[w.cardType as HomeCardType] ? t(`roles.cardHints.${w.cardType}`) : undefined} />;
}

function ReportFields({ w, set }: { w: WidgetView; set: (p: Partial<WidgetView>) => void }) {
  const { t } = useTranslation();
  const { data: catalog } = useQuery({ queryKey: ['reports'], queryFn: () => get<ReportDef[]>('/reports') });
  // A report about one asset needs that asset chosen; a board has no such choice, so those stay on the reports page.
  const reports = (catalog ?? []).filter((r) => !r.params.some((p) => p.type === 'asset'));
  const def = catalog?.find((r) => r.key === w.reportKey);
  const choices: ReportChoices = w.choices ?? {};
  const setChoices = (p: Partial<ReportChoices>) => set({ choices: { ...choices, ...p } });
  const groupParam = def?.params.find((p) => p.name === 'groupBy');
  const daysParam = def?.params.find((p) => p.name === 'days');
  const yearParam = def?.params.find((p) => p.type === 'year');
  const params = paramsFromChoices(choices);
  const { data: result } = useQuery({
    queryKey: ['dashboard-form-report', w.reportKey, params], queryFn: () => get<ReportResult>(`/reports/${w.reportKey}`, params), enabled: !!w.reportKey && w.view === 'table',
  });
  const groups = [...new Set(reports.map((r) => r.category))];
  return (
    <>
      <Select label={t('dashboards.form.report')} required searchable value={w.reportKey ?? null} data={groups.map((g) => ({ group: g, items: reports.filter((r) => r.category === g).map((r) => ({ value: r.key, label: r.title })) }))}
        onChange={(v) => set({ reportKey: v, columns: null, choices: { preset: 'last12' } })} />
      <SegmentedControl value={w.view ?? 'table'} onChange={(v) => set({ view: v as ReportView })} data={viewData(t)} />
      {def?.params.some((p) => p.name === 'range') && (
        <Select label={t('rep.period')} allowDeselect={false} value={choices.preset ?? 'last12'} onChange={(v) => setChoices({ preset: v, from: null, to: null })}
          data={PRESETS.map((x) => ({ value: x.key, label: t(`rep.presets.${x.key}`) }))} />
      )}
      {def?.params.some((p) => p.name === 'siteId') && <SiteSelect value={choices.siteId} onChange={(v) => setChoices({ siteId: v })} />}
      {groupParam && <Select label={t('rep.groupBy')} allowDeselect={false} data={groupParam.options ?? []} value={choices.groupBy ?? (groupParam.default as string | undefined) ?? null} onChange={(v) => setChoices({ groupBy: v })} />}
      {daysParam && <NumberInput label={t('rep.idleDays')} min={1} max={3650} value={choices.days ?? (daysParam.default as number | undefined) ?? ''} onChange={(v) => setChoices({ days: v === '' ? null : Number(v) })} />}
      {yearParam && <NumberInput label={t('rep.year')} min={2000} max={2100} value={choices.year ?? ''} onChange={(v) => setChoices({ year: v === '' ? null : Number(v) })} />}
      {w.view === 'table' && result && (
        <Group gap="xs"><Text fz="sm">{t('list.columns')}</Text><ReportColumnPicker columns={result.columns} chosen={w.columns ?? null} onChange={(c) => set({ columns: c })} /></Group>
      )}
    </>
  );
}

function SavedFields({ w, set }: { w: WidgetView; set: (p: Partial<WidgetView>) => void }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['saved-reports'], queryFn: listSavedReports });
  return (
    <>
      <Select label={t('dashboards.form.saved')} required searchable value={w.savedReportId ?? null} onChange={(v) => set({ savedReportId: v })}
        data={(data ?? []).map((s) => ({ value: s.id, label: `${s.name} · ${s.reportTitle}` }))} nothingFoundMessage={t('dashboards.form.noSaved')} />
      <SegmentedControl value={w.view ?? 'table'} onChange={(v) => set({ view: v as ReportView })} data={viewData(t)} />
    </>
  );
}

function KpiFields({ w, set }: { w: WidgetView; set: (p: Partial<WidgetView>) => void }) {
  const { t } = useTranslation();
  const { data: defs } = useQuery({ queryKey: ['kpis'], queryFn: () => get<KpiDef[]>('/kpis') });
  return (
    <>
      <MultiSelect label={t('rep.kpis.choose')} required searchable maxValues={MAX_KPIS} data={(defs ?? []).map((d) => ({ value: d.key, label: d.name }))} value={w.kpiKeys ?? []} onChange={(v) => set({ kpiKeys: v })} />
      <Select label={t('rep.kpis.period')} allowDeselect={false} value={String(w.months ?? 12)} onChange={(v) => set({ months: Number(v) })}
        data={MONTH_CHOICES.map((m) => ({ value: String(m), label: t(`rep.kpis.range.${m}`) }))} />
      <SiteSelect value={w.siteId} onChange={(v) => set({ siteId: v })} />
    </>
  );
}

function QueueFields({ w, set }: { w: WidgetView; set: (p: Partial<WidgetView>) => void }) {
  const { t } = useTranslation();
  const q = w.query ?? '';
  const setParam = (key: string, value: string | null) => set({ query: withQueryParam(q, key, value) });
  return (
    <>
      <Select label={t('dashboards.form.tab')} clearable placeholder={t('wo.active')} value={queryParam(q, 'tab') || null} onChange={(v) => setParam('tab', v === 'active' ? null : v)}
        data={WO_TABS.map((x) => ({ value: x.key, label: x.key === 'active' ? t('wo.active') : x.key === 'all' ? t('wo.all') : t(`woStatus.${x.key}`) }))} />
      <Select label={t('dashboards.form.view')} clearable placeholder={t('wo.all')} value={queryParam(q, 'view') || null} onChange={(v) => setParam('view', v === 'everyone' ? null : v)}
        data={WO_VIEWS.map((v) => ({ value: v, label: v === 'everyone' ? t('wo.all') : v === 'mine' ? t('wo.mine') : v === 'unassigned' ? t('wo.unassigned') : v === 'overdue' ? t('sla.lateFilter') : v === 'dueSoon' ? t('sla.dueSoonFilter') : t('sla.notStartedFilter') }))} />
      <SiteSelect value={queryParam(q, 'siteId') || null} onChange={(v) => setParam('siteId', v)} />
      <TextInput label={t('dashboards.form.query')} description={t('dashboards.form.queryHint')} placeholder="view=overdue&priority=High" value={q} onChange={(e) => set({ query: e.currentTarget.value })} />
    </>
  );
}

/** A widget's settings in a window: its title and size, then the settings of its kind. The convenience check here does not replace the server's. */
export function WidgetForm({ opened, initial, adding, onSave, onClose }: { opened: boolean; initial: WidgetView; adding: boolean; onSave: (w: WidgetView) => void; onClose: () => void }) {
  const { t } = useTranslation();
  const [w, setW] = useState<WidgetView>(initial);
  const [shown, setShown] = useState(false);
  const set = (p: Partial<WidgetView>) => setW((x) => ({ ...x, ...p }));
  const problem = validateWidget(w);
  return (
    <Modal opened={opened} onClose={onClose} title={`${adding ? t('dashboards.addWidget') : t('dashboards.editWidget')} · ${t(`dashboards.types.${w.type}`)}`} size="lg">
      <form onSubmit={(e) => { e.preventDefault(); setShown(true); if (!problem) onSave({ ...w, title: w.title?.trim() || null }); }}>
        <Stack>
          {w.type !== 'card' && <TextInput label={t('dashboards.form.title')} description={t('dashboards.form.titleHint')} maxLength={MAX_TITLE} value={w.title ?? ''} onChange={(e) => set({ title: e.currentTarget.value })} />}
          {w.type === 'card' && <CardFields w={w} set={set} />}
          {w.type === 'report' && <ReportFields w={w} set={set} />}
          {w.type === 'saved-report' && <SavedFields w={w} set={set} />}
          {w.type === 'kpi-trend' && <KpiFields w={w} set={set} />}
          {w.type === 'queue' && <QueueFields w={w} set={set} />}
          {w.type === 'link' && (
            <>
              <TextInput label={t('dashboards.form.label')} required maxLength={MAX_LABEL} value={w.label ?? ''} onChange={(e) => set({ label: e.currentTarget.value })} />
              <TextInput label={t('dashboards.form.url')} description={t('dashboards.form.urlHint')} required placeholder="https://" dir="ltr" value={w.url ?? ''} onChange={(e) => set({ url: e.currentTarget.value })} />
            </>
          )}
          {w.type === 'bulletin' && <Text c="dimmed" fz="sm">{t('dashboards.form.bulletinHint')}</Text>}
          <SegmentedControl value={w.width} onChange={(v) => set({ width: v as WidgetView['width'] })} data={[{ value: 'half', label: t('dashboards.half') }, { value: 'full', label: t('dashboards.full') }]} />
          {shown && problem && <Text c="red" fz="sm">{t(problem)}</Text>}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
            <Button data-help="dash.widget.save" type="submit">{adding ? t('common.add') : t('common.apply')}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
