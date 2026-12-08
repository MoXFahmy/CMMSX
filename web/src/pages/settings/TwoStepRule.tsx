import { useEffect, useState } from 'react';
import { Button, Card, Checkbox, Group, Stack, Text, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, get, post, put } from '@/api/client';
import type { TwoStepRule as Rule } from '@/api/types';
import { fromNow, notifyError, notifySuccess } from '@/components/utils';
import { countsText, groupHintKey, groupLabelKey, sameGroups, toggleGroup, toGroups, TWO_STEP_GROUPS } from './twoStepRule';

type LastChanged = { key: string; userName: string | null; timestamp: string };

/** Settings › Security › Two-step sign-in (0.30.0): four ticks, a count before saving, saved on its own. */
export function TwoStepRule({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['two-step-rule'], queryFn: () => get<Rule>('/settings/security/two-step') });
  const { data: last } = useQuery({
    queryKey: ['two-step-last-changed'],
    queryFn: () => api<LastChanged[]>('/activity/last-changed?entityType=Tenant&keys=security.requireTwoStepFor'),
  });
  const [groups, setGroups] = useState<string[]>([]);
  useEffect(() => { if (data) setGroups(toGroups(data.requireFor)); }, [data]);

  const dirty = !!data && !sameGroups(groups, data.requireFor);
  // The count a choice would have, asked before it is saved.
  const { data: preview } = useQuery({
    queryKey: ['two-step-preview', groups.join()],
    queryFn: () => post<{ asked: number; already: number }>('/settings/security/two-step/preview', { requireFor: groups }),
    enabled: dirty,
  });
  const save = useMutation({
    mutationFn: () => put<Rule>('/settings/security/two-step', { requireFor: groups }),
    onSuccess: async () => {
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['two-step-rule'] });
      await qc.invalidateQueries({ queryKey: ['two-step-last-changed'] });
      await qc.invalidateQueries({ queryKey: ['me'] });
    },
    onError: (e) => notifyError(e),
  });

  if (!data) return null;
  const row = last?.[0];
  const counts = dirty ? preview : data;
  return (
    <Card data-help="settings.security.two-step"><Stack>
      <Title order={5}>{t('twoStep.title')}</Title>
      <Text c="dimmed" fz="sm">{t('twoStep.intro')}</Text>
      {TWO_STEP_GROUPS.map((g) => (
        <Checkbox key={g} label={t(groupLabelKey(g))} description={t(groupHintKey(g))} disabled={!editable}
          checked={groups.includes(g)} onChange={(e) => setGroups(toggleGroup(groups, g, e.currentTarget.checked))} />
      ))}
      {counts && groups.length > 0 && <Text fz="sm" role="status">{countsText(t, counts)}</Text>}
      <Text c="dimmed" fz="xs">{t('twoStep.note')}</Text>
      {row && <Text c="dimmed" fz="xs">{t('twoStep.lastChanged', { name: row.userName ?? '—', when: fromNow(row.timestamp) })}</Text>}
      {editable && <Group><Button onClick={() => save.mutate()} loading={save.isPending} disabled={!dirty}>{t('twoStep.save')}</Button></Group>}
    </Stack></Card>
  );
}
