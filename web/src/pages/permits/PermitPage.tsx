import { useState, type ReactNode } from 'react';
import type { TFunction } from 'i18next';
import { Anchor, Badge, Button, Card, Center, Group, Image, Loader, Stack, Table, Text, Title } from '@mantine/core';
import { IconFlask, IconPrinter } from '@tabler/icons-react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { GasValue, PermitDetail } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { CodeText } from '@/components/CodeText';
import { PageHeader } from '@/components/PageHeader';
import { StatusChip } from '@/components/StatusChip';
import { pick } from '@/components/bilingual';
import { useOrgTime } from '@/components/zoned';
import { permitTone } from '@/pages/work/safetyTab';
import { ApproveDialog, CloseDialog, GasTestDialog, IssueDialog, ReasonDialog } from './PermitDialogs';
import { endsIn, shownStatus } from './permits';

type Move = 'approve' | 'issue' | 'suspend' | 'close' | 'cancel' | 'gas';

const reading = (g: GasValue) => `${g.name} ${g.value}${g.unit ? ` ${g.unit}` : ''}`;

const Row = ({ label, children }: { label: string; children: ReactNode }) => (
  <Table.Tr><Table.Td c="dimmed" w={170} style={{ verticalAlign: 'top' }}>{label}</Table.Td><Table.Td>{children}</Table.Td></Table.Tr>
);

/** The history of a permit, one line per thing that happened, oldest first. */
function historyLines(p: PermitDetail, t: TFunction): { at: string; text: string }[] {
  const h = p.history;
  const lines: { at: string | null; text: string }[] = [
    { at: h.requestedAt, text: t('permits.history.requested', { name: h.requestedByName }) },
    { at: h.approvedAt, text: t('permits.history.approved', { name: h.approvedByName }) },
    { at: h.issuedAt, text: t(h.firstIssuedAt && h.issuedAt !== h.firstIssuedAt ? 'permits.history.reissued' : 'permits.history.issued', { name: h.issuedByName }) },
    { at: h.suspendedAt, text: t('permits.history.suspended', { name: h.suspendedByName, reason: h.suspendReason ?? '' }) },
    { at: h.closedAt, text: t('permits.history.closed', { name: h.closedByName }) + (h.closeNote ? ` — ${h.closeNote}` : '') },
    { at: h.cancelledAt, text: t('permits.history.cancelled', { name: h.cancelledByName, reason: h.cancelReason ?? '' }) },
  ];
  return lines.filter((l): l is { at: string; text: string } => !!l.at).sort((a, b) => a.at.localeCompare(b.at));
}

/** Permits › one permit (0.40.0): details, answers, gas tests, signatures and history, and the moves the reader may make. */
export function PermitPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const { can } = useAuth();
  const { zone, at: fmtDateTime } = useOrgTime();
  const qc = useQueryClient();
  const [move, setMove] = useState<Move | null>(null);
  const { data: p, isLoading, error } = useQuery({ queryKey: ['permit', id], queryFn: () => get<PermitDetail>(`/permits/${id}`) });
  if (isLoading) return <Center h={300}><Loader /></Center>;
  if (error || !p) return <Center h={300}><Text c="dimmed">{error?.message ?? t('permits.notFound')}</Text></Center>;
  const reload = async () => { await qc.invalidateQueries({ queryKey: ['permit', id] }); await qc.invalidateQueries({ queryKey: ['permits'] }); await qc.invalidateQueries({ queryKey: ['permit-board'] }); };
  const now = new Date();
  const shown = shownStatus({ status: p.status, validTo: p.history.validTo }, now);
  const live = p.status === 'Requested' || p.status === 'Approved' || p.status === 'Issued' || p.status === 'Suspended';
  const close = () => setMove(null);
  const h = p.history;
  const issueLabel = h.firstIssuedAt ? t('permits.reissue') : t('permits.issue');
  return (
    <>
      <PageHeader crumbs={[{ label: t('permits.title'), to: '/permits' }, { label: p.number }]}
        title={<><CodeText>{p.number}</CodeText> · {pick(p.type.name, p.type.nameAr)}</>} subtitle={`${p.workOrder.number} · ${p.workOrder.title}`}
        badge={<span data-help="permit.page.status" style={{ display: 'inline-flex' }}><StatusChip size="md" tone={permitTone(shown)} label={t(shown === 'Expired' ? 'safety.wo.expired' : `permitStatus.${shown}`)} /></span>}
        actions={<>
          {p.canApprove && <Button data-help="permit.page.approve" onClick={() => setMove('approve')}>{t('permits.approve')}</Button>}
          {p.canIssue && <Button data-help="permit.page.issue" onClick={() => setMove('issue')}>{issueLabel}</Button>}
          {p.canSuspend && <Button data-help="permit.page.suspend" color="orange" variant="light" onClick={() => setMove('suspend')}>{t('permits.suspend')}</Button>}
          {p.canClose && <Button data-help="permit.page.close" variant="light" onClick={() => setMove('close')}>{t('permits.close')}</Button>}
          {p.canCancel && <Button data-help="permit.page.cancel" color="red" variant="light" onClick={() => setMove('cancel')}>{t('permits.cancel')}</Button>}
          {live && can(P.permitsIssue) && <Button data-help="permit.page.gas" variant="default" leftSection={<IconFlask size={16} />} onClick={() => setMove('gas')}>{t('permits.recordGas')}</Button>}
          <Button data-help="permit.page.print" variant="default" component={Link} to={`/permits/${p.id}/print`} target="_blank" leftSection={<IconPrinter size={16} />}>{t('permits.print')}</Button>
        </>} />
      <Stack gap="lg">
        <Card withBorder>
          <Title order={5} mb="xs">{t('permits.details')}</Title>
          <Table withRowBorders={false} verticalSpacing={4}>
            <Table.Tbody>
              <Row label={t('permits.workOrder')}><Anchor component={Link} to={`/work-orders/${p.workOrder.id}`}>{p.workOrder.number}</Anchor> · {p.workOrder.title}</Row>
              <Row label={t('permits.site')}>{p.site.name}</Row>
              {p.area && <Row label={t('permits.area')}>{p.area.name}</Row>}
              {p.asset && <Row label={t('permits.asset')}>{p.asset.name}</Row>}
              <Row label={t('permits.holder')}>{[p.holder.name, p.holder.companyName, p.holder.phone].filter(Boolean).join(' · ')}</Row>
              {p.description && <Row label={t('permits.description')}><Text style={{ whiteSpace: 'pre-wrap' }}>{p.description}</Text></Row>}
              {h.issuedAt && h.validTo && (
                <Row label={t('permits.validity')}>
                  {fmtDateTime(h.issuedAt)} → {fmtDateTime(h.validTo)}
                  {p.status === 'Issued' && <Text fz="sm" c="dimmed">{endsIn(h.validTo, now, t)}</Text>}
                </Row>
              )}
              {h.timesSuspended > 0 && <Row label={t('permits.timesSuspended')}>{h.timesSuspended}{h.timesExpired > 0 ? ` (${t('permits.timesExpired', { count: h.timesExpired })})` : ''}</Row>}
            </Table.Tbody>
          </Table>
        </Card>

        {p.answers.length > 0 && (
          <Card data-help="permit.page.conditions" withBorder>
            <Title order={5} mb="xs">{t('permits.questions')}</Title>
            <Table withRowBorders verticalSpacing={4}>
              <Table.Tbody>{p.answers.map((a, i) => (
                <Table.Tr key={i}><Table.Td>{pick(a.text, a.textAr)}</Table.Td><Table.Td w={140}><Badge variant="light" color={a.answer === 'Yes' ? 'teal' : 'gray'}>{t(`permitAnswer.${a.answer}`)}</Badge></Table.Td></Table.Tr>
              ))}</Table.Tbody>
            </Table>
          </Card>
        )}

        <Card withBorder>
          <Title order={5} mb="xs">{t('permits.gasTests')}</Title>
          {p.gasTests.length === 0 ? <Text c="dimmed" fz="sm">{t('permits.noGasTests')}</Text> : (
            <Table verticalSpacing={4} withRowBorders>
              <Table.Thead><Table.Tr><Table.Th>{t('permits.takenAt')}</Table.Th><Table.Th>{t('permits.readings')}</Table.Th><Table.Th>{t('permits.instrument')}</Table.Th><Table.Th>{t('permits.result')}</Table.Th></Table.Tr></Table.Thead>
              <Table.Tbody>{p.gasTests.map((g) => (
                <Table.Tr key={g.id}>
                  <Table.Td>{fmtDateTime(g.takenAt)}<Text fz="xs" c="dimmed">{g.takenByName}</Text></Table.Td>
                  <Table.Td>{g.readings.map(reading).join(' · ')}</Table.Td>
                  <Table.Td>{g.instrument ?? '—'}</Table.Td>
                  <Table.Td><Badge variant="light" color={g.passed ? 'teal' : 'red'}>{t(g.passed ? 'permits.passed' : 'permits.failed')}</Badge></Table.Td>
                </Table.Tr>
              ))}</Table.Tbody>
            </Table>
          )}
        </Card>

        <Card withBorder>
          <Title order={5} mb="xs">{t('permits.signatures')}</Title>
          {p.signatures.length === 0 ? <Text c="dimmed" fz="sm">{t('permits.noSignatures')}</Text> : (
            <Group gap="lg" align="flex-start">
              {p.signatures.map((s) => (
                <Stack key={s.id} gap={2} w={200}>
                  <Text fz="xs" c="dimmed">{s.roleName ?? t(`permitSignatureRole.${s.role}`)}{p.round > 1 ? ` · ${t('permits.round', { n: s.round })}` : ''}</Text>
                  {s.attachmentId ? <Image src={`/api/attachments/${s.attachmentId}/content`} alt={s.signedByName} h={70} fit="contain" bg="white" style={{ border: '1px solid var(--mantine-color-gray-3)', borderRadius: 4 }} />
                    : <Text fz="sm" fs="italic">{t('permits.signedBy', { name: s.signedByName, time: fmtDateTime(s.signedAt) })}</Text>}
                  <Text fz="sm" fw={500}>{s.signedByName}</Text>
                  <Text fz="xs" c="dimmed">{fmtDateTime(s.signedAt)}</Text>
                </Stack>
              ))}
            </Group>
          )}
        </Card>

        <Card withBorder>
          <Title order={5} mb="xs">{t('permits.historyTitle')}</Title>
          <Stack gap={4}>{historyLines(p, t).map((l) => (
            <Group key={`${l.at}${l.text}`} gap="sm" wrap="nowrap" align="flex-start"><Text fz="sm" c="dimmed" w={150} style={{ flexShrink: 0 }}>{fmtDateTime(l.at)}</Text><Text fz="sm">{l.text}</Text></Group>
          ))}</Stack>
        </Card>
      </Stack>

      {move === 'approve' && <ApproveDialog permit={p} onClose={close} onDone={reload} />}
      {move === 'issue' && <IssueDialog permit={p} zone={zone} onClose={close} onDone={reload} />}
      {move === 'suspend' && <ReasonDialog permit={p} move="suspend" onClose={close} onDone={reload} />}
      {move === 'cancel' && <ReasonDialog permit={p} move="cancel" onClose={close} onDone={reload} />}
      {move === 'close' && <CloseDialog permit={p} onClose={close} onDone={reload} />}
      {move === 'gas' && <GasTestDialog permit={p} zone={zone} onClose={close} onDone={reload} />}
    </>
  );
}
