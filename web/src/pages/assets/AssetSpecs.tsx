import { useState } from 'react';
import { Alert, Anchor, Button, Card, Group, Image, Loader, SimpleGrid, Stack, Text, Title } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconClipboardCheck, IconScan } from '@tabler/icons-react';
import { getBackground } from '@/api/client';
import type { AssetDetail, CustomField, NameplateReadingView } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { useAiStatus } from '@/components/aiStatus';
import { pick } from '@/components/bilingual';
import { isWorking, POLL_MS } from '@/components/nameplate/review';
import { fmtDate } from '@/components/utils';
import { NameplateReadDialog } from './NameplateReadDialog';
import { isOutside, isRating, rangeText, readButton, shownValue } from '@/components/specs';

type Props = {
  asset: AssetDetail;
  /** The asset's specification fields (custom fields marked as specifications), in order. */
  fields: CustomField[];
};

/**
 * The asset's Specifications (0.32.0): its ratings with units and range marks, the nameplate photo, "Also on the plate", the Read
 * nameplate button, and a banner while a reading waits to be checked.
 */
export function AssetSpecs({ asset, fields }: Props) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const canRecord = can(P.assetsEdit) || can(P.assetsNameplate);
  const { data: ai } = useAiStatus();
  const button = readButton(ai, canRecord);
  const [dialog, setDialog] = useState<{ readingId: string | null } | null>(null);
  const { data: waiting } = useQuery({
    queryKey: ['nameplate-readings', asset.id],
    queryFn: () => getBackground<NameplateReadingView[]>(`/assets/${asset.id}/nameplate-readings`),
    enabled: canRecord,
    refetchInterval: (q) => ((q.state.data ?? []).some((r) => isWorking(r.status)) ? POLL_MS : false),
  });
  const ready = waiting?.find((r) => r.status === 'Ready');
  const failed = waiting?.find((r) => r.status === 'Failed');
  const working = !!waiting?.some((r) => isWorking(r.status));

  const valueOf = (f: CustomField): string | null => {
    const v = asset.customFields?.[f.key];
    if (v == null || v === '') return null;
    if (f.dataType === 'Boolean') return v === 'true' ? t('common.yes') : t('common.no');
    if (f.dataType === 'Date') return fmtDate(v);
    return shownValue(f, v);
  };

  const hasPlate = !!asset.nameplatePhotoId || !!asset.nameplateText;
  if (fields.length === 0 && !hasPlate && button === 'hidden' && !ready && !failed && !working) return null;

  return (
    <Card>
      <Group justify="space-between" align="flex-start" mb="md" gap="xs">
        <Title order={5}>{t('assets.specifications')}</Title>
        {button !== 'hidden' && (
          <Stack gap={2} align="flex-end">
            <Button data-help="asset.specs.read" size="xs" variant="light" leftSection={<IconScan size={14} />} disabled={button === 'usedUp'}
              onClick={() => setDialog({ readingId: null })}>{t('nameplate.read')}</Button>
            {button === 'usedUp' && ai && <Text fz="xs" c="dimmed" ta="end">{t('nameplate.usedUp', { date: fmtDate(ai.readings.renewsOn) })}</Text>}
          </Stack>
        )}
      </Group>

      {(ready ?? failed) && (
        <Alert mb="md" color={ready ? 'yellow' : 'red'} icon={<IconClipboardCheck size={18} />}>
          <Group justify="space-between" gap="xs">
            <Text fz="sm">{ready ? t('nameplate.waiting') : t('nameplate.failedBanner')}</Text>
            <Button size="compact-sm" variant="light" onClick={() => setDialog({ readingId: (ready ?? failed)!.id })}>
              {ready ? t('nameplate.checkNow') : t('nameplate.open')}
            </Button>
          </Group>
        </Alert>
      )}
      {!ready && !failed && working && (
        <Group gap="xs" mb="md"><Loader size="xs" /><Text fz="sm" c="dimmed">{t('nameplate.reading')}</Text></Group>
      )}

      <Stack gap="md">
        {fields.length > 0 ? (
          <SimpleGrid data-help="asset.specs.fields" cols={{ base: 2, sm: 3 }} spacing="md" verticalSpacing="md">
            {fields.map((f) => {
              const raw = asset.customFields?.[f.key];
              const outside = isRating(f) && isOutside(raw, f.min, f.max);
              const range = outside ? rangeText(f.min, f.max, f.unit) : null;
              const shown = valueOf(f);
              return (
                <Stack key={f.id} gap={2} data-field={f.key}>
                  <Text fz="xs" c="dimmed">{pick(f.label, f.labelAr)}</Text>
                  <Text fz="sm" fw={500} style={{ wordBreak: 'break-word' }}>{shown ? <bdi>{shown}</bdi> : '—'}</Text>
                  {range && <Text fz="xs" c="orange" data-mark="range">{t('assets.outsideRange', { range: `⁨${range}⁩` })}</Text>}
                </Stack>
              );
            })}
          </SimpleGrid>
        ) : (
          !hasPlate && <Text fz="sm" c="dimmed">{t('nameplate.noSpecs')}</Text>
        )}

        {hasPlate && (
          <Group align="flex-start" gap="lg" wrap="wrap">
            {asset.nameplatePhotoId && (
              <Stack gap={4}>
                <Text fz="xs" c="dimmed">{t('assets.nameplatePhoto')}</Text>
                <Anchor href={`/api/attachments/${asset.nameplatePhotoId}/content`} target="_blank" rel="noreferrer">
                  <Image src={`/api/attachments/${asset.nameplatePhotoId}/content`} h={140} w="auto" fit="contain" radius="sm" alt={t('assets.nameplatePhoto')} />
                </Anchor>
              </Stack>
            )}
            {asset.nameplateText && (
              <Stack gap={4} style={{ flex: 1, minWidth: 200 }}>
                <Text fz="xs" c="dimmed">{t('nameplate.alsoOnPlate')}</Text>
                <Text fz="sm" style={{ whiteSpace: 'pre-wrap', wordBreak: 'break-word' }}>{asset.nameplateText}</Text>
              </Stack>
            )}
          </Group>
        )}
      </Stack>

      {dialog && <NameplateReadDialog asset={asset} readingId={dialog.readingId} onClose={() => setDialog(null)} />}
    </Card>
  );
}
