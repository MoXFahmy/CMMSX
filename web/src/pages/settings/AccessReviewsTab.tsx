import { Alert, Badge, Button, Card, Group, Stack, Table, Text } from '@mantine/core';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { get, post } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import { fmtDateTime, notifyError } from '@/components/utils';
import type { Review } from './accessReview';
import { helpFirst } from '@/help/shell/anchor';

export const reviewPath = (id: string) => `/settings/security/access-reviews/${id}`;

/** Settings › Security › Access reviews (0.30.0): the quarterly reviews so far, and a button to start one or carry on with the open one. */
export function AccessReviewsTab() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  // The server refuses administrators limited to some sites (a review covers everyone); they are told so and nothing is fetched.
  const limited = useAuth().me?.access?.limited === true;
  const { data, error, isLoading } = useQuery({ queryKey: ['access-reviews'], queryFn: () => get<Review[]>('/settings/security/access-reviews'), retry: false, enabled: !limited });
  const start = useMutation({
    mutationFn: () => post<Review>('/settings/security/access-reviews'),
    onSuccess: (r) => navigate(reviewPath(r.id)),
    onError: (e) => notifyError(e),
  });

  if (limited) return <Alert color="yellow" variant="light" maw={640}>{t('accessReviews.limited')}</Alert>;
  if (error) return <Alert color="yellow" variant="light" maw={640}>{error.message}</Alert>;
  if (isLoading || !data) return <Text c="dimmed">{t('accessReviews.loading')}</Text>;

  const hasOpen = data.some((r) => !r.signedOff);
  return (
    <Stack maw={900}>
      <Text c="dimmed" fz="sm">{t('accessReviews.intro')}</Text>
      <Group><Button onClick={() => start.mutate()} loading={start.isPending}>{t(hasOpen ? 'accessReviews.continue' : 'accessReviews.start')}</Button></Group>
      <Card p={0}>
        {data.length === 0 ? <Text c="dimmed" fz="sm" p="md">{t('accessReviews.none')}</Text> : (
          <Table.ScrollContainer minWidth={560}>
            <Table verticalSpacing="xs">
              <Table.Thead><Table.Tr>
                <Table.Th>{t('accessReviews.colStarted')}</Table.Th><Table.Th>{t('accessReviews.colBy')}</Table.Th>
                <Table.Th>{t('accessReviews.colStatus')}</Table.Th><Table.Th>{t('accessReviews.colProgress')}</Table.Th><Table.Th />
              </Table.Tr></Table.Thead>
              <Table.Tbody>{data.map((r, i) => (
                <Table.Tr key={r.id} {...helpFirst(i, 'settings.reviews.first')}>
                  <Table.Td>{fmtDateTime(r.startedAt)}</Table.Td>
                  <Table.Td>{r.startedByName}</Table.Td>
                  <Table.Td><Badge variant="light" color={r.signedOff ? 'teal' : 'blue'}>{t(r.signedOff ? 'accessReviews.statusSigned' : 'accessReviews.statusOpen')}</Badge>
                    {r.signedOff && <Text c="dimmed" fz="xs">{t('accessReviews.signedOff', { name: r.signedOffByName ?? '—', date: fmtDateTime(r.signedOffAt) })}</Text>}</Table.Td>
                  <Table.Td>{r.signedOff ? r.peopleCount : t('accessReviews.progress', { decided: r.decided, total: r.total })}</Table.Td>
                  <Table.Td><Button size="xs" variant="default" component={Link} to={reviewPath(r.id)}>{t('accessReviews.open')}</Button></Table.Td>
                </Table.Tr>))}</Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </Card>
    </Stack>
  );
}
