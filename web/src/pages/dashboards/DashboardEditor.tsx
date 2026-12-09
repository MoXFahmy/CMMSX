import { useState } from 'react';
import { ActionIcon, Alert, Badge, Button, Card, Group, Modal, MultiSelect, SimpleGrid, Stack, Text, TextInput, Tooltip, UnstyledButton } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconArrowDown, IconArrowUp, IconChartBar, IconChartLine, IconDeviceFloppy, IconLayoutDashboard, IconLink, IconListDetails, IconPencil, IconPinned, IconPlus, IconTrash } from '@tabler/icons-react';
import { MAX_NAME, MAX_WIDGETS, moveWidget, newWidget, problemOf, WIDGET_TYPES, type WidgetType, type WidgetView } from './dashboards';
import { shareRoles } from '@/pages/reports/savedReports';
import { helpFirst } from '@/help/shell/anchor';
import { WidgetForm } from './WidgetForm';

const TYPE_ICON: Record<WidgetType, typeof IconLink> = {
  card: IconLayoutDashboard, report: IconChartBar, 'saved-report': IconDeviceFloppy, 'kpi-trend': IconChartLine, queue: IconListDetails, link: IconLink, bulletin: IconPinned,
};

export type Draft = { name: string; sharedRoleIds: string[]; widgets: WidgetView[] };

/** What a widget in the builder says about itself: its own title, or what it shows. */
function describe(w: WidgetView, t: (k: string, o?: Record<string, unknown>) => string): string {
  if (!w.available) return t('dashboards.notAvailable');
  switch (w.type) {
    case 'card': return w.cardType ? t(`home.cards.${w.cardType}`) : '';
    case 'report': return w.reportKey ?? '';
    case 'kpi-trend': return t('dashboards.kpiCount', { n: w.kpiKeys?.length ?? 0, months: w.months ?? 12 });
    case 'queue': return w.query || t('wo.all');
    case 'link': return w.url ?? '';
    default: return '';
  }
}

/**
 * The dashboard builder (0.36.0): a name, the roles it is shared with, and the widgets in order. Add (type picker, then its settings), change,
 * remove, up and down, half or full width. Nothing is saved until Save; the server's refusals come back through `error`.
 */
export function DashboardEditor({ draft, onChange, onSave, onCancel, saving, error, canShare }:
  { draft: Draft; onChange: (d: Draft) => void; onSave: () => void; onCancel: () => void; saving: boolean; error: string | null; canShare: boolean }) {
  const { t } = useTranslation();
  const { data: roles } = useQuery({ queryKey: ['share-roles'], queryFn: shareRoles, enabled: canShare });
  const [picking, setPicking] = useState(false);
  const [form, setForm] = useState<{ widget: WidgetView; adding: boolean } | null>(null);
  const { widgets } = draft;
  const problem = problemOf(draft.name, widgets);
  const setWidgets = (next: WidgetView[]) => onChange({ ...draft, widgets: next });
  const saveWidget = (w: WidgetView) => {
    setWidgets(form?.adding ? [...widgets, w] : widgets.map((x) => (x.id === w.id ? w : x)));
    setForm(null);
  };
  return (
    <Stack gap="md">
      <Card p="md">
        <Stack gap="sm">
          <TextInput label={t('dashboards.name')} required maxLength={MAX_NAME} value={draft.name} onChange={(e) => onChange({ ...draft, name: e.currentTarget.value })} />
          {canShare && (
            <MultiSelect data-help="dash.form.share" label={t('dashboards.shareWith')} description={t('dashboards.shareHint')} searchable clearable data={(roles ?? []).map((r) => ({ value: r.id, label: r.name }))}
              value={draft.sharedRoleIds} onChange={(v) => onChange({ ...draft, sharedRoleIds: v })} />
          )}
        </Stack>
      </Card>
      {widgets.length === 0 && <Text c="dimmed" fz="sm">{t('dashboards.noWidgets')}</Text>}
      {widgets.map((w, i) => {
        const Icon = TYPE_ICON[w.type] ?? IconLink;
        const note = describe(w, t);
        return (
          <Card key={w.id} withBorder p="sm">
            <Group justify="space-between" wrap="nowrap" align="flex-start">
              <Group gap="sm" wrap="nowrap" style={{ minWidth: 0 }}>
                <Icon size={20} style={{ flexShrink: 0 }} />
                <Stack gap={0} style={{ minWidth: 0 }}>
                  <Text fw={600} fz="sm" lineClamp={1}>{(w.available && w.title) || t(`dashboards.types.${w.type}`)}</Text>
                  {note && <Text fz="xs" c="dimmed" lineClamp={1} dir="auto">{note}</Text>}
                </Stack>
                <Badge variant="default" size="sm">{t(w.width === 'full' ? 'dashboards.full' : 'dashboards.half')}</Badge>
              </Group>
              <Group gap={2} wrap="nowrap">
                {w.available && <Tooltip label={t('common.edit')}><ActionIcon variant="subtle" onClick={() => setForm({ widget: w, adding: false })} aria-label={t('common.edit')}><IconPencil size={16} /></ActionIcon></Tooltip>}
                <Tooltip label={t(w.width === 'full' ? 'dashboards.makeHalf' : 'dashboards.makeFull')}>
                  <Button {...helpFirst(i, 'dash.edit.width')} variant="subtle" size="compact-sm" onClick={() => setWidgets(widgets.map((x) => (x.id === w.id ? { ...x, width: w.width === 'full' ? 'half' : 'full' } : x)))}>
                    {t(w.width === 'full' ? 'dashboards.makeHalf' : 'dashboards.makeFull')}
                  </Button>
                </Tooltip>
                <Tooltip label={t('roles.home.up')}><ActionIcon variant="subtle" disabled={i === 0} onClick={() => setWidgets(moveWidget(widgets, i, -1))} aria-label={t('roles.home.up')}><IconArrowUp size={16} /></ActionIcon></Tooltip>
                <Tooltip label={t('roles.home.down')}><ActionIcon {...helpFirst(i, 'dash.edit.move')} variant="subtle" disabled={i === widgets.length - 1} onClick={() => setWidgets(moveWidget(widgets, i, 1))} aria-label={t('roles.home.down')}><IconArrowDown size={16} /></ActionIcon></Tooltip>
                <Tooltip label={t('common.delete')}><ActionIcon variant="subtle" color="red" onClick={() => setWidgets(widgets.filter((x) => x.id !== w.id))} aria-label={t('common.delete')}><IconTrash size={16} /></ActionIcon></Tooltip>
              </Group>
            </Group>
          </Card>
        );
      })}
      <Group justify="space-between" wrap="wrap">
        <Button data-help="dash.edit.add" variant="light" leftSection={<IconPlus size={16} />} disabled={widgets.length >= MAX_WIDGETS} onClick={() => setPicking(true)}>{t('dashboards.addWidget')}</Button>
        <Text fz="xs" c="dimmed">{t('dashboards.widgetCount', { n: widgets.length, max: MAX_WIDGETS })}</Text>
      </Group>
      {error && <Alert color="red">{error}</Alert>}
      {problem && problem.key !== 'dashboards.err.name' && <Alert color="orange" variant="light">{problem.place ? `${t('dashboards.widgetN', { n: problem.place })}: ` : ''}{t(problem.key)}</Alert>}
      <Group>
        <Button data-help="dash.edit.done" leftSection={<IconDeviceFloppy size={16} />} onClick={onSave} loading={saving} disabled={!!problem}>{t('common.save')}</Button>
        <Button variant="default" onClick={onCancel}>{t('common.cancel')}</Button>
      </Group>
      <Modal opened={picking} onClose={() => setPicking(false)} title={t('dashboards.pickType')} size="lg">
        <SimpleGrid data-help="dash.widget.type" cols={{ base: 1, sm: 2 }}>
          {WIDGET_TYPES.map((type) => {
            const Icon = TYPE_ICON[type];
            // The guide dash-cards (0.46.0) picks KPI trends: the grid has no options to select by label, so that one button has its own anchor.
            return (
              <UnstyledButton key={type} {...(type === 'kpi-trend' ? { 'data-help': 'dash.widget.kpi-trend' } : {})} p="md" onClick={() => { setPicking(false); setForm({ widget: newWidget(type, widgets.map((x) => x.id)), adding: true }); }}
                style={{ border: '1px solid var(--cmx-line)', borderRadius: 'var(--mantine-radius-md)' }}>
                <Group gap="sm" wrap="nowrap" align="flex-start">
                  <Icon size={22} style={{ flexShrink: 0 }} />
                  <Stack gap={2}><Text fw={600} fz="sm">{t(`dashboards.types.${type}`)}</Text><Text fz="xs" c="dimmed">{t(`dashboards.typeHints.${type}`)}</Text></Stack>
                </Group>
              </UnstyledButton>
            );
          })}
        </SimpleGrid>
      </Modal>
      {form && <WidgetForm key={form.widget.id} opened initial={form.widget} adding={form.adding} onSave={saveWidget} onClose={() => setForm(null)} />}
    </Stack>
  );
}
