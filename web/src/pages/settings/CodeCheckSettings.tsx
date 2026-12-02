import { Alert, Badge, Button, Card, Group, Stack, Switch, Text, Title } from '@mantine/core';
import type { UseFormReturnType } from '@mantine/form';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { getBackground, post } from '@/api/client';
import type { CodeCheckReason, CodeCheckRun, TenantSettings } from '@/api/types';
import { fromNow, notifyError } from '@/components/utils';

const RUN_KEY = ['code-check-run'];
const REASONS: CodeCheckReason[] = ['Missing', 'UnusualPair', 'PassedOver', 'CatchAll', 'NoNotes'];

/** A run still waiting or running: the page asks again every few seconds, and starting another is refused. */
export const runIsActive = (run: CodeCheckRun | null | undefined) => run?.status === 'Queued' || run?.status === 'Running';
/** "Flag these jobs" is offered only after a count that finished: the server doesn't insist on a count first, so this page does. */
export const canFlag = (run: CodeCheckRun | null | undefined) => run?.mode === 'Count' && run.status === 'Done';

/**
 * The code check (0.31.0): the switch, and the check of the last 12 months (a count first, then flagging what it found).
 * The switch is part of the settings form; the runs are their own calls and need the settings permission.
 */
export function CodeCheckSettings({ form, editable, savedEnabled }: {
  form: UseFormReturnType<{ name: string; settings: TenantSettings }>; editable: boolean; /** The switch as saved: what the server goes by. */ savedEnabled: boolean;
}) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: run } = useQuery({
    queryKey: RUN_KEY, enabled: editable,
    // 204 when it never ran. A timer's read, not the person's, so an unattended tab still ends at the idle limit.
    queryFn: async () => (await getBackground<CodeCheckRun | undefined>('/code-check/runs/latest')) ?? null,
    refetchInterval: (q) => (runIsActive(q.state.data) ? 3000 : false),
  });
  const start = useMutation({
    mutationFn: (mode: CodeCheckRun['mode']) => post<CodeCheckRun>('/code-check/runs', { mode }),
    onSuccess: (r) => qc.setQueryData(RUN_KEY, r),
    onError: notifyError,
  });
  const enabled = form.values.settings.codeCheckEnabled ?? true;
  return (
    <Card><Stack>
      <Title order={5}>{t('codeCheck.title')}</Title>
      <Switch label={t('codeCheck.settings.enable')} description={t('codeCheck.settings.enableHint')} disabled={!editable}
        {...form.getInputProps('settings.codeCheckEnabled', { type: 'checkbox' })} checked={enabled} />
      {editable && <CodeCheckRunView run={run ?? null} enabled={enabled} savedEnabled={savedEnabled} busy={start.isPending} onRun={(mode) => start.mutate(mode)} />}
    </Stack></Card>
  );
}

/** The past check as one block: what it is, the latest run and the buttons. Off whenever the check is off (in the form, or as saved). */
export function CodeCheckRunView({ run, enabled, savedEnabled, busy, onRun }: {
  run: CodeCheckRun | null; enabled: boolean; savedEnabled: boolean; busy: boolean; onRun: (mode: CodeCheckRun['mode']) => void;
}) {
  const { t } = useTranslation();
  const off = !enabled || !savedEnabled;
  const active = runIsActive(run);
  const lines = run ? REASONS.filter((r) => (run.counts[r] ?? 0) > 0) : [];
  return (
    <Stack gap="xs" data-testid="code-check-run">
      <div><Text fw={500} fz="sm">{t('codeCheck.settings.pastTitle')}</Text><Text c="dimmed" fz="xs">{t('codeCheck.settings.pastHint')}</Text></div>
      {enabled && !savedEnabled && <Text c="dimmed" fz="xs">{t('codeCheck.settings.saveFirst')}</Text>}
      {run ? (
        <Stack gap={4}>
          <Group gap="xs">
            <Badge variant="light" color={run.status === 'Failed' ? 'red' : run.status === 'Done' ? 'green' : 'blue'}>{t(`codeCheck.settings.runStatus.${run.status}`)}</Badge>
            <Text fz="sm">{t('codeCheck.settings.lastRun', { mode: t(`codeCheck.settings.mode.${run.mode}`), status: t(`codeCheck.settings.runStatus.${run.status}`) })}</Text>
          </Group>
          <Text c="dimmed" fz="xs">{t('codeCheck.settings.askedBy', { name: run.requestedByName, when: fromNow(run.requestedAt) })}</Text>
          {run.status === 'Failed' && <Alert color="red" p="xs">{t('codeCheck.settings.failed')}{run.error ? ` (${run.error})` : ''}</Alert>}
          {run.status === 'Done' && (
            <Stack gap={2}>
              <Text fw={500}>{t(run.mode === 'Count' ? 'codeCheck.settings.wouldFlag' : 'codeCheck.settings.flaggedCount', { count: run.total })}</Text>
              {run.mode === 'Count' && lines.map((r) => <Text key={r} fz="sm">{t('codeCheck.settings.reasonLine', { reason: t(`codeCheck.reason.${r}`), count: run.counts[r] })}</Text>)}
              {run.mode === 'Count' && lines.length > 0 && <Text c="dimmed" fz="xs">{t('codeCheck.settings.reasonsHint')}</Text>}
            </Stack>
          )}
        </Stack>
      ) : <Text c="dimmed" fz="sm">{t('codeCheck.settings.neverRun')}</Text>}
      <Group gap="xs">
        <Button variant="light" disabled={off || active || busy} loading={busy || active} onClick={() => onRun('Count')}>{t('codeCheck.settings.checkPast')}</Button>
        {canFlag(run) && <Button disabled={off || active || busy || run!.total === 0} loading={busy} onClick={() => onRun('Apply')}>{t('codeCheck.settings.flagThese')}</Button>}
      </Group>
    </Stack>
  );
}
