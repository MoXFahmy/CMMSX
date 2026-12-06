import { useState } from 'react';
import { Button, Card, Checkbox, Group, Modal, NumberInput, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconPlus } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import { confirmDelete } from '@/components/confirm';
import { TranslateButton } from '@/components/TranslateButton';
import { ActiveChip } from '@/components/ActiveChip';
import { handleFormError, notifyError, notifySuccess } from '@/components/utils';
import { QUALIFICATION_KINDS, kindLabel, qualificationBody, type Qualification, type QualificationKind, type QualificationValues } from './qualifications';

const blank: QualificationValues = { code: '', name: '', nameAr: '', kind: 'Licence', validityMonths: '', remindDays: 30, isActive: true };

/**
 * The catalogue of licences, certificates and training (0.41.0). Anyone who can see people sees it; <c>editable</c> (people.manage) adds the form,
 * delete and "Fill in missing Arabic". It reads the catalogue under ['qualifications'], the key the pickers share.
 */
export function QualificationsTab({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data, isFetching } = useQuery({ queryKey: ['qualifications'], queryFn: () => get<Qualification[]>('/qualifications') });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<Qualification | null>(null);
  const form = useForm({ initialValues: blank });
  const open = (x: Qualification | null) => {
    setEditing(x);
    form.setValues(x ? { code: x.code, name: x.name, nameAr: x.nameAr ?? '', kind: x.kind, validityMonths: x.validityMonths ?? '', remindDays: x.remindDays, isActive: x.isActive } : blank);
    form.clearErrors(); m.open();
  };
  const submit = form.onSubmit(async (v) => {
    const body = qualificationBody(v, editing?.rowVersion);
    try {
      if (editing) await put(`/qualifications/${editing.id}`, body); else await post('/qualifications', body);
      notifySuccess(t('common.saved')); await qc.invalidateQueries({ queryKey: ['qualifications'] }); m.close();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Card p={0}>
      <Group justify="space-between" p="md">
        <Text c="dimmed" fz="sm" maw={620}>{t('qual.hint')}</Text>
        {editable && <Group gap="xs"><TranslateButton list="qualifications" refresh={[['qualifications']]} />
          <Button size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{t('qual.new')}</Button></Group>}
      </Group>
      <DataTable minHeight={160} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')} highlightOnHover
        rowClassName={() => (editable ? 'clickable-row' : '')} onRowClick={({ record }) => editable && open(record)}
        columns={[
          { accessor: 'name', title: t('common.name'), render: (x) => <Stack gap={0}><Text fz="sm" fw={500}>{x.name}</Text><Text fz="xs" c="dimmed">{x.code}</Text></Stack> },
          { accessor: 'kind', title: t('qual.kindLabel'), render: (x) => kindLabel(x.kind, t) },
          { accessor: 'validityMonths', title: t('qual.validity'), textAlign: 'right', render: (x) => (x.validityMonths ? x.validityMonths : <Text fz="sm" c="dimmed">{t('qual.noExpiry')}</Text>) },
          { accessor: 'usedBy', title: t('qual.usedBy'), render: (x) => (x.usedBy ? <Text fz="xs" c="dimmed">{t('qual.usedByLine', x.usedBy)}</Text> : null) },
          { accessor: 'isActive', title: t('common.status'), render: (x) => <ActiveChip active={!!x.isActive} /> },
        ]} />
      {editable && <Modal opened={opened} onClose={m.close} title={editing ? t('qual.edit') : t('qual.new')} size="lg">
        <form onSubmit={submit}><Stack>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput label={t('qual.code')} required maxLength={50} {...form.getInputProps('code')} />
            <TextInput label={t('common.name')} required maxLength={200} style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} />
          </SimpleGrid>
          <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={200} {...form.getInputProps('nameAr')} />
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <Select label={t('qual.kindLabel')} required allowDeselect={false} data={QUALIFICATION_KINDS.map((k) => ({ value: k, label: kindLabel(k, t) }))}
              value={form.values.kind} onChange={(v) => v && form.setFieldValue('kind', v as QualificationKind)} error={form.errors.kind} />
            <NumberInput label={t('qual.validity')} description={t('qual.validityHint')} min={1} max={600} allowDecimal={false} {...form.getInputProps('validityMonths')} />
            <NumberInput label={t('qual.remind')} min={0} max={365} allowDecimal={false} {...form.getInputProps('remindDays')} />
          </SimpleGrid>
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="space-between">
            {editing ? <Button variant="subtle" color="red" onClick={() => confirmDelete(editing.name, async () => {
              try { await del(`/qualifications/${editing.id}`); await qc.invalidateQueries({ queryKey: ['qualifications'] }); m.close(); } catch (e) { notifyError(e); }
            })}>{t('common.delete')}</Button> : <span />}
            <Group><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
          </Group>
        </Stack></form>
      </Modal>}
    </Card>
  );
}
