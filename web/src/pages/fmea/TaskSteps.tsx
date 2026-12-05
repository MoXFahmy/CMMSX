import { useState } from 'react';
import { ActionIcon, Button, Group, Select, Stack, Text, TextInput } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { IconArrowDown, IconArrowUp, IconPlus, IconTrash } from '@tabler/icons-react';
import type { FmeaStep } from '@/api/types';
import { UnitSelect } from '@/components/ReferencePickers';

/** What a recommended task's step can ask for: OK / Not OK, a number (with a unit) or text. */
const TYPES: FmeaStep['type'][] = ['Check', 'Number', 'Text'];
export const MAX_STEPS = 30;

/**
 * The steps of a recommended task, as light rows (0.39.0): text and its Arabic, what it asks for and, for a number, its unit. The work template made
 * from the task gets them as its steps; a template's own editor has more (photos, measurement points), which a person adds there.
 */
export function TaskSteps({ value, onChange, editable }: { value: FmeaStep[]; onChange: (next: FmeaStep[]) => void; editable: boolean }) {
  const { t } = useTranslation();
  const [text, setText] = useState('');
  const set = (i: number, patch: Partial<FmeaStep>) => onChange(value.map((s, k) => (k === i ? { ...s, ...patch } : s)));
  const move = (i: number, by: number) => {
    const j = i + by;
    if (j < 0 || j >= value.length) return;
    const next = [...value]; [next[i], next[j]] = [next[j], next[i]]; onChange(next);
  };
  const add = () => {
    if (!text.trim() || value.length >= MAX_STEPS) return;
    onChange([...value, { description: text.trim(), descriptionAr: null, type: 'Check', unit: null }]);
    setText('');
  };
  return (
    <Stack gap={6}>
      <Text fz="sm" fw={500}>{t('fmea.steps')} ({value.length})</Text>
      {value.map((s, i) => (
        <Group key={i} gap={6} align="flex-end" wrap="wrap" p={6} style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 6 }}>
          <Text fz="sm" c="dimmed" w={24} ta="end" pb={6}>{i + 1}.</Text>
          <TextInput style={{ flex: '2 1 200px' }} size="xs" aria-label={t('fmea.stepText')} value={s.description} readOnly={!editable} maxLength={500}
            onChange={(e) => set(i, { description: e.currentTarget.value })} />
          <TextInput style={{ flex: '2 1 200px' }} size="xs" dir="rtl" placeholder={t('bilingual.stepAr')} aria-label={t('bilingual.stepAr')} value={s.descriptionAr ?? ''} readOnly={!editable} maxLength={500}
            onChange={(e) => set(i, { descriptionAr: e.currentTarget.value })} />
          <Select w={150} size="xs" aria-label={t('fmea.stepType')} allowDeselect={false} disabled={!editable} data={TYPES.map((x) => ({ value: x, label: t(`steps.types.${x}`) }))} value={s.type}
            onChange={(x) => set(i, { type: (x ?? 'Check') as FmeaStep['type'], unit: x === 'Number' ? s.unit : null })} />
          {s.type === 'Number' && (
            <UnitSelect w={120} size="xs" aria-label={t('fmea.stepUnit')} placeholder={t('fmea.stepUnit')} clearable disabled={!editable} value={s.unit ?? null} onChange={(u) => set(i, { unit: u })} />
          )}
          {editable && <>
            <ActionIcon variant="subtle" color="gray" size="sm" aria-label={t('fmea.moveUp')} onClick={() => move(i, -1)}><IconArrowUp size={14} /></ActionIcon>
            <ActionIcon variant="subtle" color="gray" size="sm" aria-label={t('fmea.moveDown')} onClick={() => move(i, 1)}><IconArrowDown size={14} /></ActionIcon>
            <ActionIcon variant="subtle" color="red" size="sm" aria-label={t('fmea.removeStep')} onClick={() => onChange(value.filter((_, k) => k !== i))}><IconTrash size={14} /></ActionIcon>
          </>}
        </Group>
      ))}
      {editable && value.length < MAX_STEPS && (
        <Group gap="xs">
          <TextInput style={{ flex: 1 }} size="xs" placeholder={t('pm.addStep')} aria-label={t('fmea.addStep')} value={text} maxLength={500} onChange={(e) => setText(e.currentTarget.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); add(); } }} />
          <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} onClick={add}>{t('fmea.addStep')}</Button>
        </Group>
      )}
    </Stack>
  );
}
