import { Alert, Anchor, Button, Card, Group, Loader, Stack, Text, Title } from '@mantine/core';
import { useNavigate, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconCamera, IconChevronLeft } from '@tabler/icons-react';
import type { NameplateReadingView, NameplateSaveInput } from '@/api/types';
import { confirmAction } from '@/components/confirm';
import { CodeText } from '@/components/CodeText';
import { NameplateReview } from '@/components/nameplate/NameplateReview';
import { assetLabel, findReading, queueDiscard, queueRetry, queueSave, refusedFor } from './nameplate';
import { useTech } from './useTech';

/**
 * One nameplate reading on the phone (0.32.0): the review of a reading that is ready (the shared review, compact), or what is happening
 * to it: waiting on the phone, being read, failed (try again, discard, or take new photos), refused, or an answer waiting to be sent.
 * Every answer is a queued change, so it works without signal; a refused one shows its message here and on the Sync page.
 */
export function NameplateReviewPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { id = '' } = useParams();
  const { nameplate, places, bundle, online, queue, addAll, discard } = useTech();
  const r = findReading(nameplate, id);
  const back = <Anchor fz="sm" onClick={() => navigate(-1)}><Group gap={2}><IconChevronLeft size={14} className="mirror-rtl" />{t('tech.back')}</Group></Anchor>;
  if (!r) return <Stack>{back}<Text c="dimmed">{t('nameplate.closed')}</Text></Stack>;

  const number = assetLabel(r.assetId, places, bundle?.jobs);
  const name = places?.assets.find((a) => a.id === r.assetId)?.name ?? bundle?.jobs.find((j) => j.asset?.id === r.assetId)?.asset?.name;
  const newPhotos = (
    <Button variant="default" leftSection={<IconCamera size={16} />} onClick={() => navigate(`/tech/nameplate/${r.assetId}`)}>{t('techNameplate.takeNewPhotos')}</Button>
  );

  /** A new answer replaces a refused one (its message was shown here): the refused change leaves the Sync page. */
  const answer = async (reading: NameplateReadingView, queueIt: () => Promise<void>) => {
    for (const c of refusedFor(queue, reading.id)) await discard(c);
    await queueIt();
  };
  const save = (reading: NameplateReadingView) => (body: NameplateSaveInput) => answer(reading, () => queueSave(reading, body, addAll));
  const drop = (reading: NameplateReadingView) => () => answer(reading, () => queueDiscard(reading, addAll));
  const confirmDrop = (reading: NameplateReadingView) => confirmAction(t('nameplate.discardQuestion'), drop(reading));

  return (
    <Stack gap="sm">
      {back}
      <Card withBorder p="sm">
        {number && <Text fz="xs" c="dimmed"><CodeText>{number}</CodeText></Text>}
        {name && <Text fw={600}>{name}</Text>}
        <Title order={4} mt={4}>{t('nameplate.read')}</Title>
      </Card>

      {r.message && r.reading && <Alert color="red" p="xs">{r.message}</Alert>}

      {r.state === 'saving' && <Alert color="teal">{t('techNameplate.savedWaiting')}</Alert>}
      {r.state === 'discarding' && <Alert color="gray">{t('techNameplate.discardedWaiting')}</Alert>}

      {(r.state === 'waiting' || r.state === 'working') && (
        <Card withBorder p="sm">
          <Group gap="sm" wrap="nowrap">
            {(online || r.state === 'working') && <Loader size="sm" />}
            <Text fw={600}>{r.state === 'waiting' && !online ? t('techNameplate.willRead') : t('nameplate.reading')}</Text>
          </Group>
          <Text fz="xs" c="dimmed" mt={4}>{t('nameplate.readingHint')}</Text>
        </Card>
      )}

      {r.state === 'refused' && (
        <Stack gap="xs">
          <Alert color="red" title={t('techNameplate.refused')}>{r.message}</Alert>
          <Text fz="sm">{t('techNameplate.refusedHint')} <Anchor fz="sm" onClick={() => navigate('/tech/sync')}>{t('tech.sync')}</Anchor></Text>
          {newPhotos}
        </Stack>
      )}

      {r.state === 'ready' && r.reading && (
        <div data-help="tech.nameplate.review"><NameplateReview key={r.reading.id} reading={r.reading} compact onSave={save(r.reading)} onDiscard={drop(r.reading)} /></div>
      )}

      {r.state === 'empty' && r.reading && (
        <Stack gap="xs">
          <Text c="dimmed">{t('nameplate.empty')}</Text>
          <Group gap="xs">
            {newPhotos}
            {r.reading.canDiscard && <Button variant="subtle" color="red" onClick={() => confirmDrop(r.reading!)}>{t('nameplate.discard')}</Button>}
          </Group>
        </Stack>
      )}

      {r.state === 'failed' && r.reading && (
        <Stack gap="xs">
          <Alert color="orange" title={t('nameplate.failedTitle')}>{r.reading.failure}</Alert>
          <Group gap="xs">
            <Button onClick={() => void answer(r.reading!, () => queueRetry(r.reading!, addAll))}>{t('nameplate.retry')}</Button>
            {newPhotos}
            {r.reading.canDiscard && <Button variant="subtle" color="red" onClick={() => confirmDrop(r.reading!)}>{t('nameplate.discard')}</Button>}
          </Group>
        </Stack>
      )}
    </Stack>
  );
}
