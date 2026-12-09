import { useState } from 'react';
import { Alert, Badge, Button, Card, Checkbox, Group, Modal, SimpleGrid, Stack, Text, TextInput } from '@mantine/core';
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
import { QualificationSelect } from '@/components/QualificationSelect';
import { fmtDate, handleFormError, notifyError, notifySuccess } from '@/components/utils';
import { crewTypeBody, crewTypeValues, qualificationName, stateLabel, type CrewType, type CrewTypeValues } from './qualifications';

const blank: CrewTypeValues = { code: '', name: '', nameAr: '', qualificationIds: [], isActive: true };

/**
 * Crew types (0.41.0): a name and the qualifications a team's members need. The edit window also lists the members of its teams who are
 * missing one (the server works that out), each with how their qualification stands.
 */
export function CrewTypesTab({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data, isFetching } = useQuery({ queryKey: ['crew-types'], queryFn: () => get<CrewType[]>('/crew-types') });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<CrewType | null>(null);
  const form = useForm({ initialValues: blank });
  const open = (x: CrewType | null) => {
    setEditing(x);
    form.setValues(x ? crewTypeValues(x) : blank);
    form.clearErrors(); m.open();
  };
  const refresh = async () => { await qc.invalidateQueries({ queryKey: ['crew-types'] }); await qc.invalidateQueries({ queryKey: ['teams'] }); };
  const submit = form.onSubmit(async (v) => {
    const body = crewTypeBody(v, editing?.rowVersion);
    try {
      if (editing) await put(`/crew-types/${editing.id}`, body); else await post('/crew-types', body);
      notifySuccess(t('common.saved')); await refresh(); m.close();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Card p={0}>
      <Group justify="space-between" p="md">
        <Text c="dimmed" fz="sm" maw={620}>{t('qual.crew.hint')}</Text>
        {editable && <Group gap="xs"><TranslateButton list="crew-types" refresh={[['crew-types']]} />
          <Button data-help="ppl.crew-types.new" size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{t('qual.crew.new')}</Button></Group>}
      </Group>
      <DataTable minHeight={160} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')} highlightOnHover
        rowClassName={() => (editable ? 'clickable-row' : '')} onRowClick={({ record }) => editable && open(record)}
        columns={[
          { accessor: 'name', title: t('common.name'), render: (x) => <Stack gap={0}><Text fz="sm" fw={500}>{qualificationName(x)}</Text><Text fz="xs" c="dimmed">{x.code}</Text></Stack> },
          { accessor: 'qualifications', title: t('qual.crew.qualifications'), render: (x) => (x.qualifications.length
            ? <Group gap={4}>{x.qualifications.map((q) => <Badge key={q.id} variant="default">{q.name}</Badge>)}</Group>
            : <Text fz="sm" c="dimmed">{t('qual.crew.none')}</Text>) },
          { accessor: 'teams', title: t('qual.crew.teams'), textAlign: 'right' },
          { accessor: 'missing', title: t('qual.crew.missing'), textAlign: 'right', render: (x) => (x.missing.length ? <Badge color="red" variant="light">{x.missing.length}</Badge> : <Text fz="sm" c="dimmed">0</Text>) },
          { accessor: 'isActive', title: t('common.status'), render: (x) => <ActiveChip active={!!x.isActive} /> },
        ]} />
      {editable && <Modal opened={opened} onClose={m.close} title={editing ? t('qual.crew.edit') : t('qual.crew.new')} size="lg">
        <form onSubmit={submit}><Stack>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput data-help="ppl.crew-type.code" label={t('qual.code')} required maxLength={20} {...form.getInputProps('code')} />
            <TextInput data-help="ppl.crew-type.name" label={t('common.name')} required maxLength={100} style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} />
          </SimpleGrid>
          <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={100} {...form.getInputProps('nameAr')} />
          <QualificationSelect label={t('qual.crew.qualifications')} value={form.values.qualificationIds} onChange={(ids) => form.setFieldValue('qualificationIds', ids)} error={form.errors.qualificationIds} />
          {editing && (editing.missing.length > 0
            ? <Alert color="yellow" title={t('qual.crew.missing')}><Stack gap={2}>{editing.missing.map((x) => (
              <Text key={`${x.employeeId}-${x.qualification}`} fz="sm">{t('qual.crew.missingLine', { name: x.name, team: x.teamName, qualification: x.qualification })}{' · '}
                <Text span c="dimmed" fz="sm">{stateLabel(x.state, t, fmtDate)}</Text></Text>))}</Stack></Alert>
            : editing.teams > 0 && <Text c="dimmed" fz="sm">{t('qual.crew.allCovered')}</Text>)}
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="space-between">
            {editing ? <Button variant="subtle" color="red" onClick={() => confirmDelete(qualificationName(editing), async () => {
              try { await del(`/crew-types/${editing.id}`); await refresh(); m.close(); } catch (e) { notifyError(e); }
            })}>{t('common.delete')}</Button> : <span />}
            <Group><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button data-help="ppl.crew-type.save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
          </Group>
        </Stack></form>
      </Modal>}
    </Card>
  );
}
