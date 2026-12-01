import { useEffect, useState } from 'react';
import { Button, Card, Group, Stack, Switch, Text, Textarea, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, ApiError, get, put } from '@/api/client';
import type { NetworksRule as Rule } from '@/api/types';
import { fromNow, notifyError, notifySuccess } from '@/components/utils';
import { joinRanges, ltr, parseRanges, privateParts } from './networks';

type LastChanged = { key: string; userName: string | null; timestamp: string };

/** Settings › Security › Allowed networks (0.30.0, D8): the public address ranges office users may use CMX from; saved on its own. */
export function NetworksRule({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['networks-rule'], queryFn: () => get<Rule>('/settings/security/networks') });
  const { data: last } = useQuery({
    queryKey: ['networks-last-changed'],
    queryFn: () => api<LastChanged[]>('/activity/last-changed?entityType=Tenant&keys=security.allowedNetworks'),
  });
  const [text, setText] = useState('');
  const [cover, setCover] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  useEffect(() => { if (data) { setText(joinRanges(data.ranges)); setCover(data.coverApiKeys); setProblem(null); } }, [data]);

  const ranges = parseRanges(text);
  const dirty = !!data && (ranges.join() !== data.ranges.join() || (ranges.length > 0 && cover !== data.coverApiKeys));
  const priv = privateParts(ranges);
  const save = useMutation({
    mutationFn: () => put<Rule>('/settings/security/networks', { ranges, coverApiKeys: ranges.length > 0 && cover }),
    onSuccess: async () => {
      notifySuccess(t('common.saved'));
      await qc.invalidateQueries({ queryKey: ['networks-rule'] });
      await qc.invalidateQueries({ queryKey: ['networks-last-changed'] });
    },
    onError: (e) => { if (e instanceof ApiError && e.fieldErrors.ranges) setProblem(e.fieldErrors.ranges); else notifyError(e); },
  });

  if (!data) return null;
  const row = last?.[0];
  const error = priv.length > 0 ? t('networks.privateRange', { ranges: priv.join(', ') }) : problem;
  return (
    <Card><Stack>
      <Title order={5}>{t('networks.title')}</Title>
      <Text c="dimmed" fz="sm">{t('networks.intro')}</Text>
      <Text c="dimmed" fz="sm">{t('networks.personNote')}</Text>
      <Text fz="sm" role="status">
        {data.yourAddress
          ? t('networks.yourAddress', { address: ltr(data.yourAddress) })
          : t('networks.yourAddressUnknown')}
      </Text>
      <Textarea label={t('networks.rangesLabel')} description={t('networks.rangesHint')} dir="ltr" autosize minRows={3} maxRows={10}
        placeholder="203.0.113.0/24" disabled={!editable} value={text} error={error}
        onChange={(e) => { setText(e.currentTarget.value); setProblem(null); }} />
      <Switch label={t('networks.coverApiKeys')} description={t('networks.coverApiKeysHint')} disabled={!editable || ranges.length === 0}
        checked={ranges.length > 0 && cover} onChange={(e) => setCover(e.currentTarget.checked)} />
      {row && <Text c="dimmed" fz="xs">{t('networks.lastChanged', { name: row.userName ?? '—', when: fromNow(row.timestamp) })}</Text>}
      {editable && <Group><Button onClick={() => save.mutate()} loading={save.isPending} disabled={!dirty || priv.length > 0}>{t('networks.save')}</Button></Group>}
    </Stack></Card>
  );
}
