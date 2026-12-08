import { Anchor, Badge, Card, Group, Stack, Text, Title } from '@mantine/core';
import { useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconChevronLeft } from '@tabler/icons-react';
import { fmtDate } from '@/components/utils';
import { kindLabel, stateChip, stateColor } from '@/pages/people/qualifications';
import { qualificationLine, sortedQualifications } from './myQualifications';
import { useTech } from './useTech';

/** My qualifications (0.41.0): read-only, from the phone's copy, so it reads offline. A file opens only with signal. */
export function MyQualificationsPage() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const { bundle, online } = useTech();
  const list = sortedQualifications(bundle?.myQualifications ?? [], i18n.language);
  return (
    <Stack>
      <Anchor fz="sm" onClick={() => navigate('/tech')}><Group gap={2}><IconChevronLeft size={14} className="mirror-rtl" />{t('tech.myJobs')}</Group></Anchor>
      <Title order={4} data-help="tech.qualifications.list">{t('tech.qualifications.title')}</Title>
      {list.length === 0 && <Text c="dimmed">{t('tech.qualifications.none')}</Text>}
      {list.length > 0 && <Stack data-help="tech.qualifications.cards">{list.map((q) => (
        <Card key={q.qualificationId} withBorder p="sm"><Stack gap={4}>
          <Group justify="space-between" wrap="nowrap" align="flex-start">
            <div style={{ minWidth: 0 }}>
              <Text fz="sm" fw={600}>{q.shown}</Text>
              <Text fz="xs" c="dimmed">{kindLabel(q.kind, t)}{q.number ? ` · ${t('tech.qualifications.number', { number: q.number })}` : ''}</Text>
            </div>
            <Badge variant="light" color={stateColor(q.state)}>{stateChip(q.state, t)}</Badge>
          </Group>
          <Text fz="sm">{qualificationLine(q, t, fmtDate)}</Text>
          <Text fz="xs" c="dimmed">{t('tech.qualifications.issued', { date: fmtDate(q.issuedOn) })}{q.expiresOn ? ` · ${t('tech.qualifications.expires', { date: fmtDate(q.expiresOn) })}` : ''}</Text>
          {q.fileIds.length > 0 && (online
            ? <Group gap={8}>{q.fileIds.map((id, i) => <Anchor key={id} fz="sm" href={`/api/attachments/${id}/content`} target="_blank" rel="noopener">{t('tech.qualifications.file', { n: i + 1 })}</Anchor>)}</Group>
            : <Text fz="xs" c="dimmed">{t('tech.qualifications.filesOffline')}</Text>)}
        </Stack></Card>
      ))}</Stack>}
    </Stack>
  );
}
