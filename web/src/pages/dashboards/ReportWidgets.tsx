import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Text } from '@mantine/core';
import { get } from '@/api/client';
import type { ReportResult } from '@/api/types';
import { paramsFromChoices, savedLink, type SavedReport } from '@/pages/reports/savedReports';
import { reportLink, type WidgetView } from './dashboards';
import { ReportBlock } from './ReportBlock';
import { isRefused, WidgetFailed, WidgetFrame, WidgetLoading } from './WidgetFrame';

/** A report widget: the report with its saved choices, run with the viewer's own sites and permissions. */
export function ReportWidget({ w }: { w: WidgetView }) {
  const { t } = useTranslation();
  const params = paramsFromChoices(w.choices ?? {});
  const { data, isLoading, error } = useQuery({ queryKey: ['dashboard-report', w.reportKey, params], queryFn: () => get<ReportResult>(`/reports/${w.reportKey}`, params), enabled: !!w.reportKey });
  return (
    <WidgetFrame title={w.title || data?.title || '…'} to={w.reportKey ? reportLink(w.reportKey, w.choices, w.columns) : null} linkLabel={t('dashboards.openReport')}>
      {isLoading ? <WidgetLoading /> : error ? <WidgetFailed error={error} /> : data && <ReportBlock data={data} columns={w.columns ?? null} view={w.view ?? 'table'} groupBy={w.choices?.groupBy} />}
    </WidgetFrame>
  );
}

/** A saved report widget: its saved choices and columns. If it is gone, or hidden from the viewer, it says so. */
export function SavedReportWidget({ w }: { w: WidgetView }) {
  const { t } = useTranslation();
  const id = w.savedReportId;
  const run = useQuery({ queryKey: ['dashboard-saved-run', id], queryFn: () => get<ReportResult>(`/saved-reports/${id}/run`), enabled: !!id });
  const saved = useQuery({ queryKey: ['dashboard-saved', id], queryFn: () => get<SavedReport>(`/saved-reports/${id}`), enabled: !!id });
  return (
    <WidgetFrame title={w.title || saved.data?.name || run.data?.title || '…'} to={saved.data ? savedLink(saved.data) : null} linkLabel={t('dashboards.openReport')}>
      {run.isLoading ? <WidgetLoading />
        : isRefused(run.error) ? <Text c="dimmed" fz="sm">{t('dashboards.savedGone')}</Text>
        : run.error ? <WidgetFailed error={run.error} />
        : run.data && <ReportBlock data={run.data} columns={saved.data?.columns ?? null} view={w.view ?? 'table'} groupBy={saved.data?.choices.groupBy} />}
    </WidgetFrame>
  );
}
