import { Card, Select, Stack, Text, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, get, put } from '@/api/client';
import { fromNow, notifyError, notifySuccess } from '@/components/utils';
import { IDLE_MINUTES, MAX_HOURS, idleLabel, maxLabel, type SessionsRule as Rule } from './sessions';

type LastChanged = { key: string; userName: string | null; timestamp: string };

/** Settings › Security › Sign-in length (0.30.0): sign people out after no use, and cap how long a browser sign-in lasts. Saved the moment a choice is made. */
export function SessionsRule({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['sessions-rule'], queryFn: () => get<Rule>('/settings/security/sessions') });
  const { data: last } = useQuery({
    queryKey: ['sessions-last-changed'],
    queryFn: () => api<LastChanged[]>('/activity/last-changed?entityType=Tenant&keys=security.idleMinutes&keys=security.maxSessionHours'),
  });
  const save = useMutation({
    mutationFn: (next: Rule) => put<Rule>('/settings/security/sessions', next),
    onSuccess: async () => {
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['sessions-rule'] });
      await qc.invalidateQueries({ queryKey: ['sessions-last-changed'] });
    },
    onError: (e) => notifyError(e),
  });

  if (!data) return null;
  const text = (d: ReturnType<typeof idleLabel>) => (d ? t(d.key, { count: d.count }) : '');
  const NONE = '';
  const idle = [{ value: NONE, label: t('sessions.idleNone') }, ...IDLE_MINUTES.map((m) => ({ value: String(m), label: text(idleLabel(m)) }))];
  const max = [{ value: NONE, label: t('sessions.maxNone') }, ...MAX_HOURS.map((h) => ({ value: String(h), label: text(maxLabel(h)) }))];
  const row = (key: string) => last?.find((r) => r.key === key);
  const changed = (key: string) => {
    const r = row(key);
    return r ? t('sessions.lastChanged', { name: r.userName ?? '—', when: fromNow(r.timestamp) }) : undefined;
  };
  const hint = (text: string, key: string) => <>{text}{changed(key) && <><br />{changed(key)}</>}</>;
  return (
    <Card data-help="settings.security.sessions"><Stack>
      <Title order={5}>{t('sessions.title')}</Title>
      <Text c="dimmed" fz="sm">{t('sessions.intro')}</Text>
      <Select w={320} label={t('sessions.idle')} description={hint(t('sessions.idleHint'), 'security.idleMinutes')} data={idle} allowDeselect={false}
        disabled={!editable || save.isPending} value={data.idleMinutes === null ? NONE : String(data.idleMinutes)}
        onChange={(v) => save.mutate({ ...data, idleMinutes: v ? Number(v) : null })} />
      <Select w={320} label={t('sessions.max')} description={hint(t('sessions.maxHint'), 'security.maxSessionHours')} data={max} allowDeselect={false}
        disabled={!editable || save.isPending} value={data.maxSessionHours === null ? NONE : String(data.maxSessionHours)}
        onChange={(v) => save.mutate({ ...data, maxSessionHours: v ? Number(v) : null })} />
      <Text c="dimmed" fz="xs">{t('sessions.appNote')}</Text>
    </Stack></Card>
  );
}
