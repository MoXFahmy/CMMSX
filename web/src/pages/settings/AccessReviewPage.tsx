import { useState } from 'react';
import { Alert, Badge, Button, Card, Code, Group, Progress, Stack, Text, TextInput } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { IconDownload, IconPrinter } from '@tabler/icons-react';
import dayjs from 'dayjs';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiBlob, get, post, put } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import { confirmAction } from '@/components/confirm';
import { PageHeader } from '@/components/PageHeader';
import { fmtDate, fmtDateTime, fromNow, notifyError, notifySuccess } from '@/components/utils';
import { SupportVisitsSection } from './SupportVisitsSection';
import { canSignOff, decisionBody, decisionOf, personPath, progress, sitesText, twoStepText, type Decision, type Review, type ReviewRow } from './accessReview';
import { saveBlob } from './ImportSettings';

const BASE = '/settings/security/access-reviews';
const COLOR: Record<Decision, string> = { keep: 'teal', changed: 'blue', deactivated: 'red' };

/** One person (or service account) in a review: what they can reach, and the reviewer's decision and note. */
function RowCard({ row, editable, isMe, busy, onDecide, listHelp, keepHelp }: { row: ReviewRow; editable: boolean; listHelp?: boolean; keepHelp?: boolean; isMe: boolean; busy: boolean; onDecide: (row: ReviewRow, decision: Decision, note: string) => void }) {
  const { t } = useTranslation();
  const decision = decisionOf(row);
  const [note, setNote] = useState(row.note ?? '');
  const locked = !editable || decision === 'deactivated'; // a deactivated person is done in this review
  const serviceAccount = row.kind === 'service-account';
  const choose = (d: Decision) => {
    if (d === 'changed') window.open(personPath(row), '_blank', 'noopener'); // the person opens in another tab; this review stays open
    onDecide(row, d, note);
  };
  return (
    <Card {...(listHelp ? { 'data-help': 'settings.review.list' } : {})}>
      <Stack gap="xs">
        <Group justify="space-between" align="flex-start" wrap="wrap">
          <div>
            <Group gap="xs"><Text fw={600}>{row.name}</Text>{isMe && <Badge variant="light" color="gray">{t('accessReviews.you')}</Badge>}
              {serviceAccount ? <Badge variant="light" color="grape">{t('accessReviews.serviceAccount')}</Badge> : <Badge variant="light" color="gray">{t(`accessReviews.type.${row.type}`, { defaultValue: row.type })}</Badge>}</Group>
            {row.email && <Text c="dimmed" fz="sm">{row.email}</Text>}
          </div>
          {decision && <Badge color={COLOR[decision]}>{t(`accessReviews.${decision}`)}</Badge>}
        </Group>
        <Text fz="sm">{[row.roles.join(', '), sitesText(t, row), twoStepText(t, row)].filter(Boolean).join(' · ')}</Text>
        <Text c="dimmed" fz="xs">{row.lastSignInAt ? t('accessReviews.lastSignIn', { when: fromNow(row.lastSignInAt) }) : t('accessReviews.neverSignedIn')}</Text>
        {row.keys.length > 0 && (
          <Stack gap={2}>{row.keys.map((k) => (
            <Text key={k.prefix} fz="xs" c="dimmed">{t('accessReviews.keyLine', {
              prefix: k.prefix, created: fmtDate(k.createdAt), used: k.lastUsedAt ? fmtDate(k.lastUsedAt) : t('accessReviews.never'), expires: k.expiresAt ? fmtDate(k.expiresAt) : t('accessReviews.noExpiry'),
            })}{k.readOnly ? ` · ${t('accessReviews.readOnlyKey')}` : ''}</Text>))}</Stack>
        )}
        {locked && row.note && <Text fz="sm">{row.note}</Text>}
        {!locked && (
          <Group align="flex-end" wrap="wrap">
            <Button.Group>
              <Button {...(keepHelp ? { 'data-help': 'settings.review.keep' } : {})} size="xs" variant={decision === 'keep' ? 'filled' : 'default'} color="teal" disabled={busy} aria-pressed={decision === 'keep'} onClick={() => choose('keep')}>{t('accessReviews.keep')}</Button>
              <Button size="xs" variant={decision === 'changed' ? 'filled' : 'default'} color="blue" disabled={busy} aria-pressed={decision === 'changed'} onClick={() => choose('changed')}>{t('accessReviews.changed')}</Button>
              <Button size="xs" variant="default" color="red" disabled={busy || isMe} onClick={() => confirmAction(t('accessReviews.deactivateQuestion', { name: row.name }), () => choose('deactivated'))}>{t('accessReviews.deactivate')}</Button>
            </Button.Group>
            {decision === 'changed' && <Button size="xs" variant="subtle" component={Link} to={personPath(row)} target="_blank">{t(serviceAccount ? 'accessReviews.openAccount' : 'accessReviews.openPerson')}</Button>}
            <TextInput size="xs" style={{ flex: '1 1 220px' }} aria-label={t('accessReviews.note')} placeholder={t('accessReviews.note')} maxLength={500} value={note} disabled={busy}
              onChange={(e) => setNote(e.currentTarget.value)}
              onBlur={() => { if (decision && note.trim() !== (row.note ?? '')) onDecide(row, decision, note); }} />
          </Group>
        )}
      </Stack>
    </Card>
  );
}

/** One access review (0.30.0): everyone in it with Keep, Changed or Deactivate and a note; Sign off when all are decided; then Download JSON and Print. */
export function AccessReviewPage() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { id = '' } = useParams();
  const { me } = useAuth();
  const limited = me?.access?.limited === true;
  const key = ['access-review', id];
  const { data: review, error, isLoading } = useQuery({ queryKey: key, queryFn: () => get<Review>(`${BASE}/${id}`), retry: false, enabled: !limited });

  const done = async (r: Review) => { qc.setQueryData(key, r); await qc.invalidateQueries({ queryKey: ['access-reviews'] }); };
  const decide = useMutation({
    mutationFn: (v: { row: ReviewRow; decision: Decision; note: string }) => put<Review>(`${BASE}/${id}/rows/${v.row.personId}`, decisionBody(v.decision, v.note)),
    onSuccess: async (r, v) => { await done(r); if (v.decision === 'deactivated') await qc.invalidateQueries({ queryKey: ['users'] }); },
    onError: (e) => notifyError(e),
  });
  const signOff = useMutation({
    mutationFn: () => post<Review>(`${BASE}/${id}/sign-off`),
    onSuccess: async (r) => { await done(r); notifySuccess(t('accessReviews.signedOff', { name: r.signedOffByName ?? '—', date: fmtDateTime(r.signedOffAt) })); },
    onError: (e) => notifyError(e),
  });
  const download = useMutation({
    mutationFn: async () => saveBlob(await apiBlob(`${BASE}/${id}/json`), `access-review-${dayjs(review!.signedOffAt).format('YYYY-MM-DD')}.json`),
    onError: (e) => notifyError(e),
  });

  const crumbs = [{ label: t('accessReviews.backToList'), to: '/settings/security?tab=access-reviews' }];
  if (limited) return <><PageHeader title={t('accessReviews.title')} crumbs={crumbs} /><Alert color="yellow" variant="light" maw={640}>{t('accessReviews.limited')}</Alert></>;
  if (error) return <><PageHeader title={t('accessReviews.title')} crumbs={crumbs} /><Alert color="yellow" variant="light" maw={640}>{error.message}</Alert></>;
  if (isLoading || !review) return <Text c="dimmed">{t('accessReviews.loading')}</Text>;

  const rows = review.rows ?? [];
  const { decided, total } = progress(rows);
  const open = !review.signedOff;
  // The Keep button is on the first person still to decide (a deactivated person is done and has none).
  const firstKeep = open ? rows.findIndex((r) => decisionOf(r) !== 'deactivated') : -1;
  return (
    <>
      <PageHeader title={`${t('accessReviews.title')} · ${fmtDate(review.startedAt)}`} crumbs={crumbs}
        badge={<Badge variant="light" color={open ? 'blue' : 'teal'}>{t(open ? 'accessReviews.statusOpen' : 'accessReviews.statusSigned')}</Badge>}
        actions={review.signedOff ? (
          <>
            <Button variant="default" leftSection={<IconDownload size={16} />} loading={download.isPending} onClick={() => download.mutate()}>{t('accessReviews.downloadJson')}</Button>
            <Button variant="default" leftSection={<IconPrinter size={16} />} component={Link} to={`/settings/security/access-reviews/${review.id}/print`} target="_blank">{t('accessReviews.print')}</Button>
          </>
        ) : undefined} />
      <Stack maw={900}>
        {review.rewrittenByAnonymisingOn && <Alert color="yellow" variant="light">{t('accessReviews.rewritten', { date: fmtDate(review.rewrittenByAnonymisingOn) })}</Alert>}
        <Card><Stack gap="xs">
          {open ? (
            <>
              <Text fz="sm">{t('accessReviews.progress', { decided, total })}</Text>
              <Progress value={total ? (decided / total) * 100 : 0} aria-label={t('accessReviews.progress', { decided, total })} />
              <Group>
                <Button disabled={!canSignOff(rows)} loading={signOff.isPending} onClick={() => confirmAction(t('accessReviews.signOffQuestion'), () => signOff.mutateAsync().catch(() => undefined))}>{t('accessReviews.signOff')}</Button>
                {!canSignOff(rows) && <Text c="dimmed" fz="xs">{t('accessReviews.signOffHint')}</Text>}
              </Group>
            </>
          ) : (
            <>
              <Text fz="sm">{t('accessReviews.signedOff', { name: review.signedOffByName ?? '—', date: fmtDateTime(review.signedOffAt) })}</Text>
              <Text fz="xs" c="dimmed">{t('accessReviews.fingerprint')}</Text><Code block style={{ overflowWrap: 'anywhere' }}>{review.fingerprint}</Code>
              <Text fz="xs" c="dimmed">{t('accessReviews.verificationCode')}</Text><Code>{review.verificationCode}</Code>
              <Text fz="xs" c="dimmed">{t('accessReviews.verifyLink')}</Text>
            </>
          )}
        </Stack></Card>
        <SupportVisitsSection visits={review.supportVisits} when={fmtDateTime} />
        {rows.map((r, i) => (
          <RowCard key={r.personId} listHelp={i === 0} keepHelp={i === firstKeep} row={r} editable={open} isMe={r.personId === me?.user.id} busy={decide.isPending} onDecide={(row, decision, note) => decide.mutate({ row, decision, note })} />
        ))}
      </Stack>
    </>
  );
}
