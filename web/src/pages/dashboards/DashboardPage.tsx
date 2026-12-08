import { useState } from 'react';
import { Alert, Badge, Button, Center, Loader } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconCopy, IconMailForward, IconPencil, IconTrash } from '@tabler/icons-react';
import { ApiError } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmDelete } from '@/components/confirm';
import { PageHeader } from '@/components/PageHeader';
import { notifySuccess, notifyWarning } from '@/components/utils';
import { ScheduleDialog } from '../reports/ScheduleDialog';
import { DashboardBoard } from './DashboardBoard';
import { DashboardEditor, type Draft } from './DashboardEditor';
import { copyDashboard, deleteDashboard, getDashboard, toInput, updateDashboard } from './dashboards';

/** The server's refusal in words: its field messages (it gives them in the person's language), else the error's own text. */
function refusal(err: unknown): string {
  if (err instanceof ApiError && Object.keys(err.fieldErrors).length > 0) return Object.values(err.fieldErrors).join(' ');
  return err instanceof Error ? err.message : String(err);
}

/**
 * One dashboard (0.36.0): its widgets, each worked out for the person looking; an Edit mode for the owner (or a settings manager) to build it.
 * Keyed by the dashboard id: the router keeps one page instance when only `:id` changes (Make a copy, browser Back), so without the key the
 * draft and the save error of one dashboard would show, and be saved, under another.
 */
export function DashboardPage() {
  const { id = '' } = useParams();
  return <DashboardBody key={id} />;
}

function DashboardBody() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const { can } = useAuth();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const [params, setParams] = useSearchParams();
  const [draft, setDraft] = useState<Draft | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [scheduling, setScheduling] = useState(false);
  const { data, isLoading, error } = useQuery({ queryKey: ['dashboard-board', id], queryFn: () => getDashboard(id), retry: false });
  const wantsEdit = params.get('edit') === '1' && !!data?.canEdit && !draft;
  const editing = draft ?? (wantsEdit && data ? { name: data.name, sharedRoleIds: data.sharedRoleIds, widgets: data.widgets } : null);
  const startEdit = () => { if (data) { setSaveError(null); setDraft({ name: data.name, sharedRoleIds: data.sharedRoleIds, widgets: data.widgets }); } };
  const stopEdit = () => { setDraft(null); setSaveError(null); if (params.has('edit')) { const n = new URLSearchParams(params); n.delete('edit'); setParams(n, { replace: true }); } };
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: ['dashboard-board', id] }), qc.invalidateQueries({ queryKey: ['dashboards'] })]);

  const save = useMutation({
    mutationFn: (d: Draft) => updateDashboard(id, { name: d.name.trim(), widgets: toInput(d.widgets), sharedRoleIds: d.sharedRoleIds }),
    onSuccess: async () => { await refresh(); notifySuccess(t('dashboards.saved')); stopEdit(); },
    onError: (e) => setSaveError(refusal(e)),
  });
  const copy = useMutation({
    mutationFn: () => copyDashboard(id),
    onSuccess: async (r) => {
      await qc.invalidateQueries({ queryKey: ['dashboards'] });
      if (r.dropped > 0) notifyWarning(t('dashboards.copiedDropped', { count: r.dropped })); else notifySuccess(t('dashboards.copied'));
      navigate(`/dashboards/${r.id}`);
    },
    onError: (e) => notifyWarning(refusal(e)),
  });
  const remove = useMutation({
    mutationFn: () => deleteDashboard(id),
    onSuccess: async () => { await qc.invalidateQueries({ queryKey: ['dashboards'] }); notifySuccess(t('dashboards.deleted')); navigate('/dashboards'); },
  });

  if (isLoading) return <Center h={240}><Loader /></Center>;
  if (error || !data) return <Alert color="red">{(error as Error | null)?.message ?? t('dashboards.notFound')}</Alert>;
  const live = editing === null;
  return (
    <>
      <PageHeader crumbs={[{ label: t('dashboards.title'), to: '/dashboards' }, { label: data.name }]} title={editing ? editing.name || data.name : data.name}
        subtitle={!data.mine && data.ownerName ? t('rep.saved.by', { name: data.ownerName }) : undefined}
        badge={data.sharedRoleIds.length > 0 ? <Badge variant="light">{t('rep.saved.shared')}</Badge> : undefined}
        actions={live && <>
          {data.canEdit && <Button data-help="dash.page.edit" variant="default" leftSection={<IconPencil size={16} />} onClick={startEdit}>{t('common.edit')}</Button>}
          {can(P.dashboardsManage) && <Button data-help="dash.page.email" variant="default" leftSection={<IconMailForward size={16} />} onClick={() => setScheduling(true)}>{t('rep.schedule.sendByEmail')}</Button>}
          {can(P.dashboardsManage) && <Button data-help="dash.page.copy" variant="default" leftSection={<IconCopy size={16} />} loading={copy.isPending} onClick={() => copy.mutate()}>{t('dashboards.copy')}</Button>}
          {data.canDelete && <Button variant="default" color="red" leftSection={<IconTrash size={16} />} onClick={() => confirmDelete(data.name, () => remove.mutateAsync())}>{t('common.delete')}</Button>}
        </>} />
      {editing
        ? <DashboardEditor draft={editing} onChange={setDraft} onSave={() => save.mutate(editing)} onCancel={stopEdit} saving={save.isPending} error={saveError} canShare={can(P.dashboardsManage)} />
        : data.widgets.length === 0 ? <Alert color="gray" variant="light">{t('dashboards.noWidgets')}</Alert> : <DashboardBoard widgets={data.widgets} />}
      <ScheduleDialog opened={scheduling} onClose={() => setScheduling(false)} target={{ dashboardId: data.id, name: data.name }} />
    </>
  );
}
