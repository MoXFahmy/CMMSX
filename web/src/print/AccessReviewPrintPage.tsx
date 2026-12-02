import { useEffect, useRef } from 'react';
import { Button, Center, Group, Loader, Table, Text, Title } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { IconPrinter } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { get } from '@/api/client';
import { SupportVisitsSection } from '@/pages/settings/SupportVisitsSection';
import { decisionOf, printFooter, reviewTimes, sitesText, twoStepText, type ReviewFile } from '@/pages/settings/accessReview';

/**
 * The signed access review on paper (0.30.0; the browser's Save as PDF): organization, reviewer, dates, every row with its decision, the
 * fingerprint and the link that confirms it. It reads the same file the JSON download carries, in the reader's language and direction.
 */
export function AccessReviewPrintPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const { data, error } = useQuery({ queryKey: ['access-review-file', id], queryFn: () => get<ReviewFile>(`/settings/security/access-reviews/${id}/json`), retry: false });
  const printed = useRef(false);
  useEffect(() => {
    if (!data || printed.current) return;
    printed.current = true;
    document.title = `${t('accessReviews.printTitle')} ${reviewTimes(data).signedOffDay}`;
    const h = setTimeout(() => window.print(), 400);
    return () => clearTimeout(h);
  }, [data, t]);
  if (error) return <Center h={300}><Text c="dimmed">{error.message}</Text></Center>;
  if (!data) return <Center h={300}><Loader /></Center>;
  const { snapshot: s } = data;
  const times = reviewTimes(data); // the organization's days, as the verify page shows them
  const meta: [string, string][] = [
    [t('accessReviews.printOrganization'), s.organization], [t('accessReviews.printReviewer'), s.reviewer],
    [t('accessReviews.printStarted'), times.started], [t('accessReviews.printSignedOff'), times.signedOff],
    [t('accessReviews.printPeople'), String(s.rows.length)], [t('accessReviews.printVersion'), s.cmxVersion],
  ];
  return (
    <div className="print-doc">
      <style>{'@page { size: A4 landscape; margin: 10mm; }'}</style>
      <Title order={2} mb="xs">{t('accessReviews.printTitle')}</Title>
      <Table withRowBorders={false} mb="md" w="auto"><Table.Tbody>{meta.map(([k, v]) => (
        <Table.Tr key={k}><Table.Td c="dimmed" pe="lg">{k}</Table.Td><Table.Td fw={500}>{v}</Table.Td></Table.Tr>))}</Table.Tbody></Table>
      <Table withTableBorder withColumnBorders fz="xs" verticalSpacing={4}>
        <Table.Thead><Table.Tr>
          <Table.Th>{t('common.name')}</Table.Th><Table.Th>{t('accessReviews.printType')}</Table.Th><Table.Th>{t('accessReviews.printRoles')}</Table.Th><Table.Th>{t('accessReviews.printSites')}</Table.Th>
          <Table.Th>{t('accessReviews.printTwoStep')}</Table.Th><Table.Th>{t('accessReviews.printLastSignIn')}</Table.Th><Table.Th>{t('accessReviews.printDecision')}</Table.Th>
        </Table.Tr></Table.Thead>
        <Table.Tbody>{s.rows.map((r) => {
          const d = decisionOf(r);
          return (
            <Table.Tr key={r.personId} style={{ breakInside: 'avoid' }}>
              <Table.Td><Text fz="xs" fw={600}>{r.name}</Text>{r.email && <Text fz="xs" c="dimmed">{r.email}</Text>}
                {r.keys.length > 0 && <Text fz="xs" c="dimmed">{t('accessReviews.printKeys')}: {r.keys.map((k) => k.prefix).join(', ')}</Text>}</Table.Td>
              <Table.Td>{r.kind === 'service-account' ? t('accessReviews.serviceAccount') : t(`accessReviews.type.${r.type}`, { defaultValue: r.type })}</Table.Td>
              <Table.Td>{r.roles.join(', ')}</Table.Td>
              <Table.Td>{sitesText(t, r)}</Table.Td>
              <Table.Td>{twoStepText(t, r)}</Table.Td>
              <Table.Td>{times.day(r.lastSignInAt)}</Table.Td>
              <Table.Td>{d ? t(`accessReviews.${d}`) : '—'}{r.note && <Text fz="xs" c="dimmed" style={{ overflowWrap: 'anywhere' }}>{r.note}</Text>}</Table.Td>
            </Table.Tr>
          );
        })}</Table.Tbody>
      </Table>
      <SupportVisitsSection visits={s.supportVisits} when={times.at} compact />
      <div style={{ marginTop: 16, borderTop: '1px solid #ccc', paddingTop: 8 }}>
        <Text fz="xs" c="dimmed">{t('accessReviews.verificationCode')}</Text>
        <Text fz="xs" ff="monospace">{data.verificationCode}</Text>
        <Text fz="xs" c="dimmed" mt={6}>{t('accessReviews.printVerifyAt')}</Text>
        <Text fz="xs" ff="monospace" dir="ltr" style={{ overflowWrap: 'anywhere' }}>{printFooter(data.verificationCode, data.fingerprint, window.location.origin)}</Text>
      </div>
      <Group justify="center" mt="xl" className="no-print"><Button onClick={() => window.print()} leftSection={<IconPrinter size={16} />}>{t('accessReviews.printButton')}</Button></Group>
    </div>
  );
}
