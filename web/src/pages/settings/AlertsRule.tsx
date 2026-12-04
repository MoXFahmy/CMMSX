import { Card, Stack, Switch, Text, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, get, put } from '@/api/client';
import type { AlertsRule as Rule } from '@/api/types';
import { fromNow, notifyError, notifySuccess } from '@/components/utils';

type LastChanged = { key: string; userName: string | null; timestamp: string };

/** Settings › Security › Sign-in alerts (0.30.0): e-mail people about a sign-in from a new device or country; saved the moment it is switched. */
export function AlertsRule({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['alerts-rule'], queryFn: () => get<Rule>('/settings/security/alerts') });
  const { data: last } = useQuery({
    queryKey: ['alerts-last-changed'],
    queryFn: () => api<LastChanged[]>('/activity/last-changed?entityType=Tenant&keys=security.signInAlerts'),
  });
  const save = useMutation({
    mutationFn: (on: boolean) => put<Rule>('/settings/security/alerts', { on }),
    onSuccess: async () => {
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['alerts-rule'] });
      await qc.invalidateQueries({ queryKey: ['alerts-last-changed'] });
    },
    onError: (e) => notifyError(e),
  });

  if (!data) return null;
  const row = last?.[0];
  return (
    <Card><Stack>
      <Title order={5}>{t('signInAlerts.title')}</Title>
      <Text c="dimmed" fz="sm">{t('signInAlerts.intro')}</Text>
      <Switch label={t('signInAlerts.switch')} description={t('signInAlerts.switchHint')} disabled={!editable || save.isPending}
        checked={data.on} onChange={(e) => save.mutate(e.currentTarget.checked)} />
      <Text c="dimmed" fz="xs">{t('signInAlerts.noAddress')}</Text>
      {row && <Text c="dimmed" fz="xs">{t('signInAlerts.lastChanged', { name: row.userName ?? '—', when: fromNow(row.timestamp) })}</Text>}
    </Stack></Card>
  );
}
