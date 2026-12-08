import { useEffect, useRef, useState } from 'react';
import { ActionIcon, Alert, Box, Button, Group, Image, Loader, Modal, SimpleGrid, Stack, Text } from '@mantine/core';
import { Dropzone, type FileRejection } from '@mantine/dropzone';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconCamera, IconRefresh, IconX } from '@tabler/icons-react';
import { api, post } from '@/api/client';
import type { NameplateReadingView, NameplateSaveInput } from '@/api/types';
import { NameplateReview } from '@/components/nameplate/NameplateReview';
import { useNameplateReading } from '@/components/nameplate/NameplateTracker';
import { isWorking } from '@/components/nameplate/review';
import { shouldTrack, trackReading, untrackReading } from '@/components/nameplate/tracking';
import { shrunkForm } from '@/components/photos';
import { confirmAction } from '@/components/confirm';
import { notifyError, notifySuccess } from '@/components/utils';

/**
 * The server's limits (NameplateEndpoints): 1 to 3 photos, each a JPEG, PNG or WebP of at most 10 MB. A picked photo is shrunk before it is
 * sent (1600 px, JPEG 85 %, as on the phone): a camera photo of several MB would be over the AI's image limit.
 */
const MAX_PHOTOS = 3;
const MAX_BYTES = 10 * 1024 * 1024;
const PHOTO_TYPES = ['image/jpeg', 'image/png', 'image/webp'];

type Props = {
  asset: { id: string; assetNumber: string };
  /** A reading already waiting (the banner's "Check now"); without one the dialog starts at the photos. */
  readingId?: string | null;
  onClose: () => void;
};

/**
 * Read nameplate (0.32.0): pick or drop 1–3 photos of the plate, send them (shrunk), wait while they are read (asked every 3 s), then check the
 * values. However it goes away while the reading is still to come (Close, the X, Escape, a route change, or closed during the upload),
 * the reading is watched while the app is open and a notice links back to the asset. Mount it only while open, so each opening starts
 * fresh.
 */
export function NameplateReadDialog({ asset, readingId: firstId, onClose }: Props) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [readingId, setReadingId] = useState<string | null>(firstId ?? null);
  const [files, setFiles] = useState<File[]>([]);
  const [sending, setSending] = useState(false);
  const [busy, setBusy] = useState(false);
  // Thumbnails of the picked photos, made and released with them (also safe when effects run twice in development).
  const [previews, setPreviews] = useState<string[]>([]);
  useEffect(() => {
    const urls = files.map((f) => URL.createObjectURL(f));
    setPreviews(urls);
    return () => urls.forEach((u) => URL.revokeObjectURL(u));
  }, [files]);
  const { data: reading, error, refetch, isFetching } = useNameplateReading(readingId);
  const status = (error as { status?: number } | null)?.status;
  const gone = status === 404 || status === 403;

  // While the dialog shows a reading, it gives no notice for it.
  useEffect(() => { if (readingId) untrackReading(readingId); }, [readingId]);

  // The hand-off to the tracker, however the dialog goes away: on unmount, from the last state it showed. An upload that finishes after
  // it has gone is handed over in `send`.
  const mounted = useRef(true);
  const last = useRef({ readingId, reading, error, asset });
  useEffect(() => { last.current = { readingId, reading, error, asset }; });
  useEffect(() => {
    mounted.current = true;
    if (last.current.readingId) untrackReading(last.current.readingId); // back after development's simulated unmount
    return () => {
      mounted.current = false;
      const l = last.current;
      if (l.readingId && shouldTrack(l.readingId, l.reading, l.error)) trackReading({ id: l.readingId, assetId: l.asset.id, label: l.asset.assetNumber });
    };
  }, []);

  const refreshWaiting = () => {
    void qc.invalidateQueries({ queryKey: ['nameplate-readings', asset.id] });
    void qc.invalidateQueries({ queryKey: ['ai-status'] });
  };


  const add = (dropped: File[]) => {
    const next = [...files, ...dropped];
    if (next.length > MAX_PHOTOS) notifyError(new Error(t('nameplate.tooMany')));
    setFiles(next.slice(0, MAX_PHOTOS));
  };
  const reject = (rejections: FileRejection[]) =>
    notifyError(new Error(rejections.map((r) => t('nameplate.rejected', { name: r.file.name })).join(' ')));

  const send = async () => {
    setSending(true);
    try {
      const fd = await shrunkForm(files, (f) => new Error(t('nameplate.unreadablePhoto', { name: f.name })));
      const created = await api<{ id: string }>(`/assets/${asset.id}/nameplate-readings`, { method: 'POST', body: fd });
      refreshWaiting();
      // Closed while the photos were going up: the reading exists and is queued, so watch it.
      if (!mounted.current) { trackReading({ id: created.id, assetId: asset.id, label: asset.assetNumber }); return; }
      setFiles([]);
      setReadingId(created.id);
    } catch (e) { notifyError(e); } finally { setSending(false); }
  };

  const save = async (body: NameplateSaveInput) => {
    await post(`/nameplate-readings/${readingId}/save`, body); // a refusal goes back to the review, which shows it
    notifySuccess(t('nameplate.saved'));
    void qc.invalidateQueries({ queryKey: ['asset', asset.id] });
    void qc.invalidateQueries({ queryKey: ['assets'] });
    void qc.invalidateQueries({ queryKey: ['attachments', 'Asset', asset.id] });
    void qc.invalidateQueries({ queryKey: ['brands'] });
    void qc.invalidateQueries({ queryKey: ['nameplate-reading', readingId] });
    refreshWaiting();
    onClose();
  };

  const discard = async () => {
    await post(`/nameplate-readings/${readingId}/discard`);
    notifySuccess(t('nameplate.discarded'));
    void qc.invalidateQueries({ queryKey: ['nameplate-reading', readingId] });
    refreshWaiting();
    onClose();
  };

  const retry = async () => {
    setBusy(true);
    try {
      const again = await post<NameplateReadingView>(`/nameplate-readings/${readingId}/retry`);
      qc.setQueryData(['nameplate-reading', readingId], again);
      refreshWaiting();
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };

  const body = () => {
    if (!readingId) {
      return (
        <Stack gap="sm">
          <Text size="sm">{t('nameplate.photosHint')}</Text>
          <Text size="xs" c="dimmed">{t('nameplate.frameHint')}</Text>
          {files.length < MAX_PHOTOS && (
            <Dropzone data-help="asset.nameplate.drop" onDrop={add} onReject={reject} accept={PHOTO_TYPES} maxSize={MAX_BYTES} multiple loading={sending}>
              <Group justify="center" gap="md" mih={90} style={{ pointerEvents: 'none' }}>
                <IconCamera size={36} stroke={1.4} color="var(--cmx-action)" />
                <Stack gap={0}><Text fw={500}>{t('nameplate.drop')}</Text><Text fz="sm" c="dimmed">{t('nameplate.dropTypes')}</Text></Stack>
              </Group>
            </Dropzone>
          )}
          {files.length > 0 && (
            <SimpleGrid cols={3} spacing="xs">
              {files.map((f, i) => (
                <Box key={`${i}-${f.name}`} pos="relative">
                  <Image src={previews[i]} h={110} fit="cover" radius="sm" alt={f.name} />
                  <ActionIcon size="sm" variant="filled" color="dark" pos="absolute" top={4} style={{ insetInlineEnd: 4 }} disabled={sending}
                    aria-label={t('nameplate.removePhoto')} onClick={() => setFiles(files.filter((_, j) => j !== i))}>
                    <IconX size={14} />
                  </ActionIcon>
                </Box>
              ))}
            </SimpleGrid>
          )}
          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
            <Button data-help="asset.nameplate.send" onClick={() => void send()} disabled={files.length === 0} loading={sending}>{t('nameplate.send')}</Button>
          </Group>
        </Stack>
      );
    }
    if (gone || reading?.status === 'Saved' || reading?.status === 'Discarded') return <Text size="sm">{t('nameplate.closed')}</Text>;
    if (error && !reading) {
      return (
        <Alert color="red" title={t('nameplate.failedTitle')}>
          <Stack gap="xs" align="flex-start">
            <Text size="sm">{(error as Error).message}</Text>
            <Button size="xs" variant="light" leftSection={<IconRefresh size={14} />} loading={isFetching} onClick={() => void refetch()}>{t('nameplate.retry')}</Button>
          </Stack>
        </Alert>
      );
    }
    if (!reading || isWorking(reading.status)) {
      return (
        <Stack align="center" gap="xs" py="lg">
          <Loader size="md" />
          <Text fw={500}>{t('nameplate.reading')}</Text>
          <Text size="sm" c="dimmed" ta="center">{t('nameplate.readingHint')}</Text>
          <Button variant="default" mt="xs" onClick={onClose}>{t('common.close')}</Button>
        </Stack>
      );
    }
    if (reading.status === 'Failed') {
      return (
        <Alert color="red" title={t('nameplate.failedTitle')}>
          <Stack gap="xs" align="flex-start">
            {reading.failure && <Text size="sm">{reading.failure}</Text>}
            <Group gap="xs">
              <Button size="xs" leftSection={<IconRefresh size={14} />} loading={busy} onClick={() => void retry()}>{t('nameplate.retry')}</Button>
              {reading.canDiscard && (
                <Button size="xs" variant="subtle" color="red" disabled={busy}
                  onClick={() => confirmAction(t('nameplate.discardQuestion'), async () => { try { await discard(); } catch (e) { notifyError(e); } })}>
                  {t('nameplate.discard')}
                </Button>
              )}
            </Group>
          </Stack>
        </Alert>
      );
    }
    return <div data-help="asset.nameplate.review"><NameplateReview key={reading.id} reading={reading} onSave={save} onDiscard={discard} /></div>;
  };

  return (
    <Modal opened onClose={onClose} size="lg" title={t('nameplate.dialogTitle', { asset: asset.assetNumber })}>
      {body()}
    </Modal>
  );
}
