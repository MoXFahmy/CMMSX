import { useState } from 'react';
import { Button, Group, Modal, Select, SimpleGrid, Stack, Text } from '@mantine/core';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { notifyError, notifySuccess } from '@/components/utils';
import { bulkBody, bulkReady, type BulkRatings } from './health';

const AXES = ['safety', 'production', 'cost', 'environment'] as const;
const SCALE = ['1', '2', '3', '4', '5'] as const;
const NONE: BulkRatings = { safety: null, production: null, cost: null, environment: null, likelihood: null };

/** "Assess criticality" for the ticked assets (0.37.0): the same five ratings as the Health tab, applied to all of them. Their level then follows the organization's matrix. */
export function BulkAssessModal({ ids, onClose, onDone }: { ids: string[]; onClose: () => void; onDone: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [ratings, setRatings] = useState<BulkRatings>(NONE);
  const [busy, setBusy] = useState(false);
  const consequence = SCALE.map((n) => ({ value: n, label: `${n} · ${t(`healthTab.consequence.${n}`)}` }));
  const likelihood = SCALE.map((n) => ({ value: n, label: `${n} · ${t(`healthTab.likelihoodScale.${n}`)}` }));
  const apply = async () => {
    setBusy(true);
    try {
      const r = await post<{ updated: number }>('/assets/criticality/bulk', bulkBody(ids, ratings));
      notifySuccess(t('assessBulk.done', { count: r.updated }));
      await Promise.all([qc.invalidateQueries({ queryKey: ['assets'] }), qc.invalidateQueries({ queryKey: ['asset'] }), qc.invalidateQueries({ queryKey: ['asset-health'] })]);
      onDone();
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={t('assessBulk.title')} size="lg">
      <Stack>
        <Text fz="sm" c="dimmed">{t('assessBulk.selected', { count: ids.length })}</Text>
        <Text fz="sm" c="dimmed">{t('assessBulk.hint')}</Text>
        <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md">
          {AXES.map((axis) => (
            <Select key={axis} label={t(`healthTab.axis.${axis}`)} description={t(`healthTab.axisHelp.${axis}`)} data={consequence} value={ratings[axis]} clearable placeholder={t('healthTab.notRated')}
              onChange={(v) => setRatings({ ...ratings, [axis]: v })} />
          ))}
          <Select label={t('healthTab.likelihood')} description={t('healthTab.likelihoodHelp')} data={likelihood} value={ratings.likelihood} clearable placeholder={t('healthTab.notRated')}
            onChange={(v) => setRatings({ ...ratings, likelihood: v })} />
        </SimpleGrid>
        {!bulkReady(ratings) && <Text fz="xs" c="dimmed">{t('assessBulk.needs')}</Text>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button onClick={apply} loading={busy} disabled={!bulkReady(ratings)}>{t('assessBulk.apply')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
