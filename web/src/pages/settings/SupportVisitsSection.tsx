import { Card, Stack, Table, Text, Title } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { ReviewVisit } from './accessReview';

/**
 * The CWorks support visits of an access review's period (0.30.1): who came, when, why and how many changes they made. An empty list (also
 * for a review signed before 0.30.1) says so. `when` writes a time as the screen or the printed page shows times.
 */
export function SupportVisitsSection({ visits, when, compact = false }: { visits: ReviewVisit[] | null | undefined; when: (iso: string) => string; compact?: boolean }) {
  const { t } = useTranslation();
  const list = visits ?? [];
  const body = list.length === 0 ? <Text c="dimmed" fz="sm">{t('support.reviewNone')}</Text> : (
    <Table withTableBorder={compact} withColumnBorders={compact} fz={compact ? 'xs' : 'sm'} verticalSpacing={compact ? 4 : 'xs'}>
      <Table.Thead><Table.Tr>
        <Table.Th>{t('support.reviewOperator')}</Table.Th><Table.Th>{t('support.reviewStarted')}</Table.Th><Table.Th>{t('support.reviewEnded')}</Table.Th>
        <Table.Th>{t('support.reviewReason')}</Table.Th><Table.Th>{t('support.reviewChanges')}</Table.Th>
      </Table.Tr></Table.Thead>
      <Table.Tbody>{list.map((v, i) => (
        <Table.Tr key={`${v.startedAt}-${i}`} style={{ breakInside: 'avoid' }}>
          <Table.Td>{v.operatorName}</Table.Td>
          <Table.Td>{when(v.startedAt)}</Table.Td>
          <Table.Td>{v.endedAt ? when(v.endedAt) : t('support.reviewOpen')}</Table.Td>
          <Table.Td style={{ overflowWrap: 'anywhere' }}>{v.reason || '—'}</Table.Td>
          <Table.Td>{v.changes}</Table.Td>
        </Table.Tr>))}</Table.Tbody>
    </Table>
  );
  if (compact) return <div style={{ marginTop: 16 }}><Title order={4} mb={6}>{t('support.reviewVisits')}</Title>{body}</div>;
  return <Card><Stack gap="xs"><Title order={5}>{t('support.reviewVisits')}</Title>{body}</Stack></Card>;
}
