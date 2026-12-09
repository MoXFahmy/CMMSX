import { useState } from 'react';
import { ActionIcon, Button, Card, Group, Modal, Stack, Switch, Table, Text, TextInput, Textarea, Title } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconEdit, IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { Hazard } from '@/api/types';
import { ActiveChip } from '@/components/ActiveChip';
import { TranslateButton } from '@/components/TranslateButton';
import { pick } from '@/components/bilingual';
import { confirmDelete } from '@/components/confirm';
import { notifyError, notifySuccess } from '@/components/utils';
import { precautionLines } from './safety';
import { showSaveError } from './saveError';
import { StandardListButton } from './StandardListButton';

const MAX_HAZARDS = 200;
const blank = { code: '', name: '', nameAr: '', precautions: '', precautionsAr: '', isActive: true };

/** Settings › Permits and safety › Hazards (0.40.0): the organization's hazards and the precautions against each, one per line, in both languages. */
export function HazardsTab({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['hazards'], queryFn: () => get<Hazard[]>('/hazards') });
  const rows = data ?? [];
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<Hazard | null>(null);
  const form = useForm({ initialValues: blank });
  const refresh = () => qc.invalidateQueries({ queryKey: ['hazards'] });
  const open = (h: Hazard | null) => {
    setEditing(h); form.clearErrors();
    form.setValues(h ? { code: h.code, name: h.name, nameAr: h.nameAr ?? '', precautions: h.precautions ?? '', precautionsAr: h.precautionsAr ?? '', isActive: h.isActive } : blank);
    m.open();
  };
  const submit = form.onSubmit(async (v) => {
    try {
      if (editing) await put(`/hazards/${editing.id}`, { ...v, rowVersion: editing.rowVersion }); else await post('/hazards', v);
      notifySuccess(t('common.saved')); await refresh(); m.close();
    } catch (e) { showSaveError(e, form.setErrors, () => { m.close(); return refresh(); }); }
  });
  return (
    <Card>
      <Group justify="space-between" mb="xs" wrap="wrap">
        <div><Title order={5}>{t('safety.hazards.title')}</Title><Text fz="sm" c="dimmed">{t('safety.hazards.hint', { count: rows.length, max: MAX_HAZARDS })}</Text></div>
        {editable && <Group gap="xs">
          <StandardListButton />
          <TranslateButton list="hazards" refresh={[['hazards']]} />
          <Button data-help="settings.safety.hazard-new" size="xs" leftSection={<IconPlus size={14} />} disabled={rows.length >= MAX_HAZARDS} onClick={() => open(null)}>{t('safety.hazards.new')}</Button>
        </Group>}
      </Group>
      <Table.ScrollContainer minWidth={520}>
        <Table striped>
          <Table.Thead><Table.Tr><Table.Th>{t('common.code')}</Table.Th><Table.Th>{t('common.name')}</Table.Th><Table.Th>{t('safety.hazards.precautions')}</Table.Th><Table.Th /></Table.Tr></Table.Thead>
          <Table.Tbody>
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={4}><Text fz="sm" c="dimmed">{t('safety.hazards.none')}</Text></Table.Td></Table.Tr>}
            {rows.map((h) => (
              <Table.Tr key={h.id}>
                <Table.Td><Text fz="sm" fw={600}>{h.code}</Text></Table.Td>
                <Table.Td><Group gap={6}><Text fz="sm">{pick(h.name, h.nameAr)}</Text>{!h.isActive && <ActiveChip active={false} />}</Group></Table.Td>
                <Table.Td><Text fz="sm" c="dimmed">{t('safety.hazards.precautionCount', { count: precautionLines(pick(h.precautions ?? '', h.precautionsAr)).length })}</Text></Table.Td>
                <Table.Td>{editable && <Group gap={4} justify="flex-end" wrap="nowrap">
                  <ActionIcon variant="subtle" aria-label={t('common.edit')} onClick={() => open(h)}><IconEdit size={16} /></ActionIcon>
                  <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => confirmDelete(pick(h.name, h.nameAr), async () => {
                    try { await del(`/hazards/${h.id}`); await refresh(); } catch (e) { notifyError(e); } }, t('safety.hazards.deleteBody'))}><IconTrash size={16} /></ActionIcon>
                </Group>}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      <Modal opened={opened} onClose={m.close} title={editing ? t('safety.hazards.edit') : t('safety.hazards.new')} size="lg">
        <form onSubmit={submit}><Stack>
          <Group grow align="flex-start">
            <TextInput data-help="settings.safety.hazard-code" label={t('common.code')} required maxLength={20} {...form.getInputProps('code')} />
            <TextInput data-help="settings.safety.hazard-name" label={t('common.name')} required maxLength={100} {...form.getInputProps('name')} />
            <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={100} {...form.getInputProps('nameAr')} />
          </Group>
          <Textarea label={t('safety.hazards.precautions')} description={t('safety.hazards.precautionsHint')} autosize minRows={3} maxRows={8} maxLength={800} {...form.getInputProps('precautions')} />
          <Textarea label={t('safety.hazards.precautionsAr')} dir="rtl" autosize minRows={3} maxRows={8} maxLength={800} {...form.getInputProps('precautionsAr')} />
          <Switch label={t('common.active')} description={t('safety.inactiveHint')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="flex-end"><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button data-help="settings.safety.hazard-save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack></form>
      </Modal>
    </Card>
  );
}
