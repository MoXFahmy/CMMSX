import { useEffect, useRef, useState } from 'react';
import { ActionIcon, Alert, Anchor, Box, Button, Card, Group, Image, Stack, Text, Title } from '@mantine/core';
import { useNavigate, useParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconCamera, IconChevronLeft, IconPhoto, IconX } from '@tabler/icons-react';
import { fmtDateTime, notifyError } from '@/components/utils';
import { CodeText } from '@/components/CodeText';
import { shrink } from '@/components/photos';
import { assetLabel, MAX_PHOTOS, queueReading, stateText } from './nameplate';
import { useTech } from './useTech';

type Shot = { blob: Blob; url: string };

/**
 * Read nameplate on the phone (0.32.0): 1 to 3 photos of an asset's plate from the camera or the gallery, shrunk on the phone, then
 * Send. It works without signal: the photos and the press wait on the phone and are read once they are sent. Below, this asset's
 * readings as the phone knows them.
 */
export function NameplatePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { assetId = '' } = useParams();
  const { places, bundle, online, addAll, nameplate } = useTech();
  const [shots, setShots] = useState<Shot[]>([]);
  const [busy, setBusy] = useState(false);
  const camera = useRef<HTMLInputElement>(null);
  const gallery = useRef<HTMLInputElement>(null);
  const kept = useRef<Shot[]>([]);
  useEffect(() => { kept.current = shots; }, [shots]);
  // The previews are the phone's own memory: let them go when the page closes.
  useEffect(() => () => { for (const s of kept.current) URL.revokeObjectURL(s.url); }, []);

  const number = assetLabel(assetId, places, bundle?.jobs);
  const name = places?.assets.find((a) => a.id === assetId)?.name ?? bundle?.jobs.find((j) => j.asset?.id === assetId)?.asset?.name;
  const enabled = !!bundle?.nameplate?.enabled;
  const mine = nameplate.filter((r) => r.assetId === assetId);

  const pick = async (files: FileList | null) => {
    const chosen = Array.from(files ?? []);
    for (const input of [camera.current, gallery.current]) if (input) input.value = '';
    if (chosen.length === 0) return;
    if (shots.length + chosen.length > MAX_PHOTOS) { notifyError(new Error(t('nameplate.tooMany'))); return; }
    try {
      const shrunk = await Promise.all(chosen.map((f) => shrink(f)));
      setShots((s) => [...s, ...shrunk.map((blob) => ({ blob, url: URL.createObjectURL(blob) }))]);
    } catch (e) { notifyError(e); }
  };

  const remove = (i: number) => setShots((s) => { URL.revokeObjectURL(s[i].url); return s.filter((_, j) => j !== i); });

  const send = async () => {
    setBusy(true);
    try {
      const press = await queueReading(assetId, shots.map((s) => s.blob), addAll);
      for (const s of shots) URL.revokeObjectURL(s.url);
      setShots([]);
      navigate(`/tech/nameplate-reading/${press}`);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };

  return (
    <Stack gap="sm">
      <Anchor fz="sm" onClick={() => navigate(-1)}><Group gap={2}><IconChevronLeft size={14} className="mirror-rtl" />{t('tech.back')}</Group></Anchor>
      <Card withBorder p="sm">
        {number && <Text fz="xs" c="dimmed"><CodeText>{number}</CodeText></Text>}
        {name && <Text fw={600}>{name}</Text>}
        <Title order={4} mt={4}>{t('nameplate.read')}</Title>
      </Card>

      {!enabled && <Alert color="gray" p="xs">{t('techNameplate.unavailable')}</Alert>}
      {enabled && (
        <Card withBorder p="sm">
          <Stack gap="xs">
            <Text fz="sm">{t('nameplate.frameHint')}</Text>
            <Text fz="xs" c="dimmed">{t('nameplate.photosHint')}</Text>
            {shots.length > 0 && (
              <Group gap="xs">
                {shots.map((s, i) => (
                  <Box key={s.url} pos="relative">
                    <Image src={s.url} alt={t('nameplate.photo', { n: i + 1 })} h={96} w={96} fit="cover" radius="sm" />
                    <ActionIcon size="sm" color="red" variant="filled" pos="absolute" top={4} style={{ insetInlineEnd: 4 }}
                      aria-label={t('nameplate.removePhoto')} onClick={() => remove(i)}><IconX size={12} /></ActionIcon>
                  </Box>
                ))}
              </Group>
            )}
            <Group gap={6}>
              {/* The camera, or photos already on the phone (capture alone opens only the camera on Android). */}
              <Button data-help="tech.nameplate.photo" size="sm" variant="light" leftSection={<IconCamera size={16} />} disabled={shots.length >= MAX_PHOTOS} onClick={() => camera.current?.click()}>{t('tech.takePhoto')}</Button>
              <Button size="sm" variant="default" leftSection={<IconPhoto size={16} />} disabled={shots.length >= MAX_PHOTOS} onClick={() => gallery.current?.click()}>{t('tech.pickPhoto')}</Button>
            </Group>
            <input ref={camera} type="file" accept="image/*" capture="environment" hidden onChange={(e) => void pick(e.currentTarget.files)} />
            <input ref={gallery} type="file" accept="image/*" multiple hidden onChange={(e) => void pick(e.currentTarget.files)} />
            <Button data-help="tech.nameplate.send" disabled={shots.length === 0} loading={busy} onClick={() => void send()}>{t('nameplate.send')}</Button>
            {!online && <Text fz="xs" c="dimmed">{t('techNameplate.willRead')}</Text>}
          </Stack>
        </Card>
      )}

      {mine.length > 0 && (
        <Card withBorder p="sm">
          <Text fw={600} mb={6}>{t('techNameplate.readings')}</Text>
          {mine.map((r) => (
            <Group key={r.key} justify="space-between" wrap="nowrap" py={4} style={{ cursor: 'pointer' }} onClick={() => navigate(`/tech/nameplate-reading/${r.key}`)}>
              <Text fz="sm">{fmtDateTime(r.createdAt)}</Text>
              <Text fz="sm" c={r.state === 'refused' || r.state === 'failed' ? 'red' : 'dimmed'} ta="end" lineClamp={2}>{stateText(r, online)}</Text>
            </Group>
          ))}
        </Card>
      )}
    </Stack>
  );
}
