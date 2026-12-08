import { useEffect, useState } from 'react';
import { Anchor, Badge, Button, Card, Group, Pagination, Select, Stack, Table, Text } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { ApiError, get, post } from '@/api/client';
import type { PmReviewResponse, PmReviewRow } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { confirmAction } from '@/components/confirm';
import { useHierarchy } from '@/components/LocationPicker';
import { fmtNumber, notifyError, notifySuccess } from '@/components/utils';
import { REVIEW_FILTERS, REVIEW_PAGE_SIZE, applyAsk, applyBody, canApply, compliancePercent, intervalLabel, reviewParams, suggestionColor, type ReviewFilter } from './review';
import { helpFirst } from '@/help/shell/anchor';

/** The review's rows: the PM, its interval now and suggested, how it did over 12 months and why, with Apply and Open PM. */
export function ReviewTable({ rows, canApply: mayApply, onApply }: { rows: PmReviewRow[]; canApply: boolean; onApply: (r: PmReviewRow) => void }) {
  const { t } = useTranslation();
  if (rows.length === 0) return <Text c="dimmed" py="md">{t('pmReview.none')}</Text>;
  // Apply shows only on a PM with a suggestion the user may apply: the first of those rows carries the anchor, once.
  const firstApply = rows.findIndex((r) => mayApply && canApply(r));
  return (
    <Table.ScrollContainer minWidth={980}>
      <Table verticalSpacing="xs" highlightOnHover>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('pmReview.pm')}</Table.Th>
            <Table.Th>{t('pmReview.template')}</Table.Th>
            <Table.Th ta="end">{t('pmReview.assets')}</Table.Th>
            <Table.Th>{t('pmReview.interval')}</Table.Th>
            <Table.Th ta="end">{t('pmReview.compliance')}</Table.Th>
            <Table.Th ta="end">{t('pmReview.completed')}</Table.Th>
            <Table.Th ta="end">{t('pmReview.findings')}</Table.Th>
            <Table.Th ta="end">{t('pmReview.breakdowns')}</Table.Th>
            <Table.Th>{t('pmReview.why')}</Table.Th>
            <Table.Th />
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((r, i) => {
            const pct = compliancePercent(r.compliance);
            const suggested = r.suggestedFrequency != null && r.suggestedUnit != null;
            return (
              <Table.Tr key={r.scheduleId} style={{ verticalAlign: 'top' }}>
                <Table.Td>
                  <Text {...helpFirst(i, 'pm.review.first')} fw={600} fz="sm">{r.code}</Text>
                  <Text fz="sm">{r.name}</Text>
                  <Text fz="xs" c="dimmed">{r.siteName}</Text>
                </Table.Td>
                <Table.Td><Text fz="sm">{r.templateName ?? '—'}</Text></Table.Td>
                <Table.Td ta="end">{fmtNumber(r.assetsCovered)}</Table.Td>
                <Table.Td>
                  <Stack gap={4}>
                    <Text fz="sm">{suggested ? t('pmReview.change', { from: intervalLabel(r.frequency, r.unit, t), to: intervalLabel(r.suggestedFrequency!, r.suggestedUnit!, t) }) : intervalLabel(r.frequency, r.unit, t)}</Text>
                    <Badge variant="light" size="sm" color={suggestionColor(r.suggestion)} w="fit-content">{t(`pmReview.suggestion.${r.suggestion}`)}</Badge>
                  </Stack>
                </Table.Td>
                <Table.Td ta="end">{pct == null ? '—' : `${pct}%`}</Table.Td>
                <Table.Td ta="end">{fmtNumber(r.completedVisits)}</Table.Td>
                <Table.Td ta="end">{fmtNumber(r.findings)}</Table.Td>
                <Table.Td ta="end">{fmtNumber(r.linkedBreakdowns)}</Table.Td>
                <Table.Td><Stack gap={2}>{r.reasons.map((x, i) => <Text key={i} fz="xs">{x}</Text>)}</Stack></Table.Td>
                <Table.Td>
                  <Group gap="xs" justify="flex-end" wrap="nowrap">
                    {mayApply && canApply(r) && <Button {...helpFirst(i === firstApply ? 0 : 1, 'pm.review.apply')} size="xs" onClick={() => onApply(r)}>{t('pmReview.apply')}</Button>}
                    <Anchor component={Link} to={`/pm/schedules/${r.scheduleId}`} fz="sm" style={{ whiteSpace: 'nowrap' }}>{t('pmReview.open')}</Anchor>
                  </Group>
                </Table.Td>
              </Table.Tr>
            );
          })}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

/** PM › Review (0.39.0): each active fixed-interval PM judged on its own last 12 months, with a suggested interval a planner can apply. */
export function ReviewTab() {
  const { t } = useTranslation();
  const { terms, can } = useAuth();
  const qc = useQueryClient();
  const { data: h } = useHierarchy();
  const [siteId, setSiteId] = useState<string | null>(null);
  const [suggestion, setSuggestion] = useState<ReviewFilter>('default');
  const [page, setPage] = useState(1);
  useEffect(() => setPage(1), [siteId, suggestion]);
  const { data, isFetching } = useQuery({
    queryKey: ['pm-review', siteId, suggestion, page], placeholderData: (prev) => prev,
    queryFn: () => get<PmReviewResponse>('/pm-review', reviewParams({ siteId, suggestion, page })),
  });
  const reload = () => qc.invalidateQueries({ queryKey: ['pm-review'] });
  const apply = useMutation({
    mutationFn: (r: PmReviewRow) => post<{ id: string }>(`/pm-review/${r.scheduleId}/apply`, applyBody(r)),
    onSuccess: async (_, r) => { notifySuccess(t('pmReview.applied', { code: r.code })); await reload(); await qc.invalidateQueries({ queryKey: ['pm-schedules'] }); },
    // A PM changed since the review was worked out answers 409 with the server's words: show them, and show the list as it is now.
    onError: async (e) => { notifyError(e); if (e instanceof ApiError && e.status === 409) await reload(); },
  });
  const c = data?.counts;
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / REVIEW_PAGE_SIZE));
  const badge = (key: 'getDone' | 'shorten' | 'lengthen', color: string) => (
    <Badge component="button" type="button" key={key} size="lg" variant={suggestion === key ? 'filled' : 'light'} color={color} style={{ cursor: 'pointer' }}
      aria-pressed={suggestion === key} onClick={() => setSuggestion(suggestion === key ? 'default' : key)}>
      {t(`pmReview.suggestion.${key[0].toUpperCase()}${key.slice(1)}`)}: {fmtNumber(c?.[key] ?? 0)}
    </Badge>
  );
  return (
    <Stack>
      <Text c="dimmed" fz="sm">{t('pmReview.hint')}</Text>
      <Card p="sm">
        <Group gap="xs" align="flex-end" wrap="wrap">
          <Select label={terms.site} data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} value={siteId} onChange={setSiteId} clearable placeholder={t('common.all')} w={220} />
          <Select data-help="pm.review.show" label={t('pmReview.show')} data={REVIEW_FILTERS.map((f) => ({ value: f, label: t(`pmReview.filter.${f}`) }))} value={suggestion}
            onChange={(v) => setSuggestion((v as ReviewFilter | null) ?? 'default')} allowDeselect={false} w={240} />
          <Group gap="xs" ms="auto" wrap="wrap">
            {badge('getDone', 'red')}{badge('shorten', 'orange')}{badge('lengthen', 'teal')}
            <Badge size="lg" variant="outline" color="gray">{t('pmReview.suggestion.None')}: {fmtNumber(c?.none ?? 0)}</Badge>
            <Badge size="lg" variant="outline" color="gray">{t('pmReview.suggestion.TooNew')}: {fmtNumber(c?.tooNew ?? 0)}</Badge>
          </Group>
        </Group>
      </Card>
      <Card p="sm" style={{ opacity: isFetching ? 0.7 : 1 }}>
        <ReviewTable rows={data?.rows ?? []} canApply={can(P.pmManage)} onApply={(r) => confirmAction(applyAsk(r, t), () => apply.mutate(r))} />
        {pages > 1 && <Group justify="center" mt="md"><Pagination total={pages} value={page} onChange={setPage} /></Group>}
      </Card>
    </Stack>
  );
}
