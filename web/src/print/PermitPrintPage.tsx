import { useEffect, useRef, type ReactNode } from 'react';
import { Button, Center, Group, Image, Loader, Table, Text, Title } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { IconPrinter } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { get } from '@/api/client';
import type { PermitDetail, PermitSignature, WorkOrderSafety } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { pick } from '@/components/bilingual';
import { fmtZoned } from '@/components/zoned';
import { directionOf, pickLanguage } from '@/language';
import { enumLabel } from '@/pages/safety/safety';
import { shownStatus } from '@/pages/permits/permits';
import { lockState } from '@/pages/work/safetyTab';
import { imagesSettled } from '@/pages/work/printWait';

const BORDER = '1px solid #999';

const Section = ({ title, children }: { title: string; children: ReactNode }) => (
  <div style={{ marginTop: 14, breakInside: 'avoid' }}>
    <Title order={5} mb={4} style={{ borderBottom: BORDER, paddingBottom: 2 }}>{title}</Title>
    {children}
  </div>
);

/** A signature on paper: its picture, or "signed by {name} at {time}" when it has none (the sample data and any picture lost), with the name and time under it. */
function SignatureBox({ s, role, round, at }: { s: PermitSignature; role: string; round: string | null; at: (v: string) => string }) {
  const { t } = useTranslation();
  return (
    <div style={{ border: BORDER, padding: 6, width: '31%', minHeight: 100, breakInside: 'avoid' }}>
      <Text fz="xs" c="dimmed">{role}{round ? ` · ${round}` : ''}</Text>
      {s.attachmentId
        ? <Image src={`/api/attachments/${s.attachmentId}/content`} alt={s.signedByName} h={56} fit="contain" />
        : <Text fz="sm" fs="italic" mt={6}>{t('permits.signedBy', { name: s.signedByName, time: at(s.signedAt) })}</Text>}
      <Text fz="xs" fw={600} mt={4}>{s.signedByName}</Text>
      <Text fz="xs">{at(s.signedAt)}</Text>
    </div>
  );
}

/**
 * The printed permit (spec §3.7), A4 portrait, in the reader's language and direction: the permit and its place and holder, validity, the hazards and their
 * precautions, the isolations with lock numbers and states, the questions and answers, the gas tests, the signatures, and the suspension and close history.
 * A separate component from the page so it can be shown without fetching.
 */
export function PermitPrintBody({ p, safety, orgName, logoUrl, language, timeZone, now = new Date() }: { p: PermitDetail; safety: WorkOrderSafety; orgName: string; logoUrl?: string | null; language: string; timeZone?: string; now?: Date }) {
  const { t } = useTranslation();
  const lang = pickLanguage(language);
  /** Every time on the paper is the organization's own clock, in the reader's language. */
  const fmtDateTime = (v: string | null | undefined) => fmtZoned(v, timeZone, lang === 'ar' ? 'ar-EG-u-nu-latn' : 'en-GB');
  const shown = shownStatus({ status: p.status, validTo: p.history.validTo }, now);
  const h = p.history;
  const meta: [string, string][] = [
    [t('permits.type'), pick(p.type.name, p.type.nameAr)], [t('common.status'), t(shown === 'Expired' ? 'safety.wo.expired' : `permitStatus.${shown}`)],
    [t('permits.workOrder'), `${p.workOrder.number} · ${p.workOrder.title}`], [t('permits.site'), p.site.name],
    ...(p.area ? [[t('permits.area'), p.area.name] as [string, string]] : []), ...(p.asset ? [[t('permits.asset'), p.asset.name] as [string, string]] : []),
    [t('permits.holder'), [p.holder.name, p.holder.companyName, p.holder.phone].filter(Boolean).join(' · ')],
    ...(h.issuedAt && h.validTo ? [[t('permits.validity'), `${fmtDateTime(h.issuedAt)} → ${fmtDateTime(h.validTo)}`] as [string, string]] : []),
    ...(p.description ? [[t('permits.description'), p.description] as [string, string]] : []),
  ];
  const history: string[] = [
    ...(h.suspendedAt ? [t('permits.history.suspended', { name: h.suspendedByName, reason: h.suspendReason ?? '' }) + ` · ${fmtDateTime(h.suspendedAt)}`] : []),
    ...(h.closedAt ? [t('permits.history.closed', { name: h.closedByName }) + ` · ${fmtDateTime(h.closedAt)}${h.closeNote ? ` — ${h.closeNote}` : ''}`] : []),
    ...(h.cancelledAt ? [t('permits.history.cancelled', { name: h.cancelledByName, reason: h.cancelReason ?? '' }) + ` · ${fmtDateTime(h.cancelledAt)}`] : []),
  ];
  return (
    <div data-help="permit.print.page" className="print-doc" dir={directionOf(lang)} lang={lang}>
      <style>{'@page { size: A4 portrait; margin: 10mm; }'}</style>
      <Group justify="space-between" align="flex-start" wrap="nowrap">
        <div>
          <Text fz="sm" c="dimmed">{orgName}</Text>
          <Title order={2}>{t('permits.printTitle')}</Title>
          <Text fz="lg" fw={700}>{p.number}</Text>
        </div>
        {logoUrl && <Image src={logoUrl} alt="" h={50} w="auto" fit="contain" />}
      </Group>
      <Table withRowBorders={false} mt="xs" verticalSpacing={2}><Table.Tbody>{meta.map(([k, v]) => (
        <Table.Tr key={k}><Table.Td c="dimmed" w={150} style={{ verticalAlign: 'top' }}>{k}</Table.Td><Table.Td fw={500} style={{ overflowWrap: 'anywhere' }}>{v}</Table.Td></Table.Tr>))}</Table.Tbody></Table>

      {safety.hazards.length > 0 && (
        <Section title={t('safety.wo.hazards')}>
          <ul style={{ margin: 0, paddingInlineStart: 18 }}>{safety.hazards.map((x) => <li key={x.stepId}><Text fz="sm">{x.description}</Text></li>)}</ul>
        </Section>
      )}

      {safety.isolations.length > 0 && (
        <Section title={t('safety.wo.locks')}>
          <Table withTableBorder withColumnBorders fz="xs" verticalSpacing={2}>
            <Table.Thead><Table.Tr><Table.Th>{t('permits.point')}</Table.Th><Table.Th>{t('permits.lockNo')}</Table.Th><Table.Th>{t('common.status')}</Table.Th>
              <Table.Th>{t('permits.lockTimes')}</Table.Th></Table.Tr></Table.Thead>
            <Table.Tbody>{safety.isolations.map((r) => (
              <Table.Tr key={r.id} style={{ breakInside: 'avoid' }}>
                <Table.Td><Text fz="xs" fw={600}>{r.code}</Text><Text fz="xs">{r.where}</Text><Text fz="xs" c="dimmed">{enumLabel('energy', r.energyType, t)} · {enumLabel('lock', r.lockType, t)}</Text></Table.Td>
                <Table.Td>{r.lockNumber ?? '—'}</Table.Td>
                <Table.Td>{t(`safety.wo.state.${lockState(r)}`)}</Table.Td>
                <Table.Td>
                  {r.appliedAt && <Text fz="xs">{t('permits.lockOn', { time: fmtDateTime(r.appliedAt), name: r.appliedByName ?? '' })}</Text>}
                  {r.verifiedAt && <Text fz="xs">{t('permits.lockChecked', { time: fmtDateTime(r.verifiedAt), name: r.verifiedByName ?? '' })}</Text>}
                  {r.removedAt && <Text fz="xs">{t('permits.lockOff', { time: fmtDateTime(r.removedAt), name: r.removedByName ?? '' })}</Text>}
                  {r.signedOffAt && <Text fz="xs">{t('permits.lockSignedOff', { time: fmtDateTime(r.signedOffAt), name: r.signedOffByName ?? '' })}</Text>}
                </Table.Td>
              </Table.Tr>))}</Table.Tbody>
          </Table>
        </Section>
      )}

      {p.answers.length > 0 && (
        <Section title={t('permits.questions')}>
          <Table withTableBorder withColumnBorders fz="xs" verticalSpacing={2}><Table.Tbody>{p.answers.map((a, i) => (
            <Table.Tr key={i}><Table.Td>{pick(a.text, a.textAr)}</Table.Td><Table.Td w={110}>{t(`permitAnswer.${a.answer}`)}</Table.Td></Table.Tr>))}</Table.Tbody></Table>
        </Section>
      )}

      {p.gasTests.length > 0 && (
        <Section title={t('permits.gasTests')}>
          <Table withTableBorder withColumnBorders fz="xs" verticalSpacing={2}>
            <Table.Thead><Table.Tr><Table.Th>{t('permits.takenAt')}</Table.Th><Table.Th>{t('permits.readings')}</Table.Th><Table.Th>{t('permits.instrument')}</Table.Th><Table.Th>{t('permits.result')}</Table.Th></Table.Tr></Table.Thead>
            <Table.Tbody>{p.gasTests.map((g) => (
              <Table.Tr key={g.id} style={{ breakInside: 'avoid' }}>
                <Table.Td>{fmtDateTime(g.takenAt)}<Text fz="xs" c="dimmed">{g.takenByName}</Text></Table.Td>
                <Table.Td>{g.readings.map((x) => `${x.name} ${x.value}${x.unit ? ` ${x.unit}` : ''}`).join(' · ')}</Table.Td>
                <Table.Td>{g.instrument ?? '—'}</Table.Td>
                <Table.Td>{t(g.passed ? 'permits.passed' : 'permits.failed')}</Table.Td>
              </Table.Tr>))}</Table.Tbody>
          </Table>
        </Section>
      )}

      {p.signatures.length > 0 && (
        <Section title={t('permits.signatures')}>
          <Group gap="xs" align="stretch" wrap="wrap">{p.signatures.map((s) => (
            <SignatureBox key={s.id} s={s} role={s.roleName ?? t(`permitSignatureRole.${s.role}`)} round={p.round > 1 ? t('permits.round', { n: s.round }) : null} at={fmtDateTime} />))}</Group>
        </Section>
      )}

      {history.length > 0 && (
        <Section title={t('permits.historyTitle')}>{history.map((l) => <Text key={l} fz="sm">{l}</Text>)}</Section>
      )}
    </div>
  );
}

/** The printed permit page (/permits/:id/print, outside the app layout): reads the permit and its work order's safety, then opens the print dialog once. */
export function PermitPrintPage() {
  const { t, i18n } = useTranslation();
  const { id = '' } = useParams();
  const { me } = useAuth();
  const { data: p, error } = useQuery({ queryKey: ['permit', id], queryFn: () => get<PermitDetail>(`/permits/${id}`), retry: false });
  const { data: safety } = useQuery({ queryKey: ['work-order-safety', p?.workOrder.id], queryFn: () => get<WorkOrderSafety>(`/work-orders/${p!.workOrder.id}/safety`), enabled: !!p });
  const printed = useRef(false);
  useEffect(() => {
    if (!p || !safety || printed.current) return;
    printed.current = true;
    document.title = `${t('permits.printTitle')} ${p.number}`;
    // The signatures and the logo load after the data: wait for them (5 s at most), as the job card does, so the paper never shows empty boxes.
    const timer = setTimeout(() => void imagesSettled(Array.from(document.images), 5000).then(() => window.print()), 400);
    return () => clearTimeout(timer);
  }, [p, safety, t]);
  if (error) return <Center h={300}><Text c="dimmed">{error.message}</Text></Center>;
  if (!p || !safety) return <Center h={300}><Loader /></Center>;
  const logoUrl = me?.tenant.settings.logoVersion ? `/api/settings/logo?v=${me.tenant.settings.logoVersion}` : null;
  return (
    <>
      <PermitPrintBody p={p} safety={safety} orgName={me?.tenant.name ?? ''} logoUrl={logoUrl} language={i18n.language} timeZone={me?.tenant.settings.timeZone || undefined} />
      <Group justify="center" mt="xl" className="no-print"><Button onClick={() => window.print()} leftSection={<IconPrinter size={16} />}>{t('permits.printButton')}</Button></Group>
    </>
  );
}
