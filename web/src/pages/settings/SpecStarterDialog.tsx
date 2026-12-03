import { useState } from 'react';
import { Button, Checkbox, Group, Loader, Modal, MultiSelect, Radio, Stack, Text } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { Category, SpecStarter } from '@/api/types';
import { notifyError, notifySuccess } from '@/components/utils';

/** What Attach sends: the picked categories and the ticked ratings. */
export const attachBody = (categoryIds: string[], ticked: string[]) => ({ categoryIds, ratingKeys: ticked });

type Pick = { id: string; name: string };

/** The dialog's form: a starter, its ratings (all ticked at first), the categories, and Attach (not before one category is picked). */
export function SpecStarterForm({ starters, categories, busy, loading, failed, onAttach }: {
  starters: SpecStarter[]; categories: Pick[]; busy: boolean; loading?: boolean; failed?: boolean; onAttach: (starterKey: string, body: ReturnType<typeof attachBody>) => void;
}) {
  const { t } = useTranslation();
  const [picked, setPicked] = useState<string | null>(null);
  const [unticked, setUnticked] = useState<string[]>([]);
  const [categoryIds, setCategoryIds] = useState<string[]>([]);
  const starter = starters.find((s) => s.key === picked) ?? starters[0];
  if (loading) return <Group justify="center" p="md"><Loader size="sm" /></Group>;
  if (failed) return <Text c="red" fz="sm">{t('settings.templatesFailed')}</Text>;
  if (!starter) return <Text c="dimmed" fz="sm">{t('settings.noStarters')}</Text>;
  const ticked = starter.ratings.map((r) => r.key).filter((k) => !unticked.includes(k));
  return (
    <Stack>
      <Radio.Group label={t('settings.templateStarter')} value={starter.key} onChange={(v) => { setPicked(v); setUnticked([]); }}>
        <Stack gap={4} mt={4}>{starters.map((s) => <Radio key={s.key} value={s.key} label={s.name} />)}</Stack>
      </Radio.Group>
      <MultiSelect label={t('settings.templateCategories')} description={t('settings.templateCategoriesHint')} data={categories.map((c) => ({ value: c.id, label: c.name }))}
        value={categoryIds} onChange={setCategoryIds} searchable clearable />
      <Stack gap={4}>
        <Text fz="sm" fw={500}>{t('settings.templateRatings')}</Text>
        {starter.ratings.map((r) => (
          <Checkbox key={r.key} checked={ticked.includes(r.key)} label={r.unit ? `${r.label} (${r.unit})` : r.label}
            onChange={(e) => { const on = e.currentTarget.checked; setUnticked((u) => (on ? u.filter((k) => k !== r.key) : [...u, r.key])); }} />
        ))}
      </Stack>
      <Group justify="flex-end">
        <Button disabled={categoryIds.length === 0 || ticked.length === 0} loading={busy} onClick={() => onAttach(starter.key, attachBody(categoryIds, ticked))}>{t('settings.attach')}</Button>
      </Group>
    </Stack>
  );
}

/** "Add specification template": attaches a starter's ratings to asset categories as specification fields. */
export function SpecStarterDialog({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: starters, isLoading, isError } = useQuery({ queryKey: ['spec-starters'], queryFn: () => get<SpecStarter[]>('/specifications/starters'), enabled: opened });
  const { data: cats } = useQuery({ queryKey: ['categories'], queryFn: () => get<Category[]>('/asset-categories'), enabled: opened });
  const attach = useMutation({
    mutationFn: ({ key, body }: { key: string; body: ReturnType<typeof attachBody> }) => post<{ created: number; reused: number }>(`/specifications/starters/${key}/attach`, body),
    onSuccess: async (r) => { notifySuccess(t('settings.attached', { created: r.created, reused: r.reused })); await qc.invalidateQueries({ queryKey: ['custom-fields'] }); onClose(); },
    onError: notifyError,
  });
  return (
    <Modal opened={opened} onClose={onClose} title={t('settings.addTemplate')}>
      <SpecStarterForm starters={starters ?? []} categories={cats ?? []} busy={attach.isPending} loading={isLoading} failed={isError} onAttach={(key, body) => attach.mutate({ key, body })} />
    </Modal>
  );
}
