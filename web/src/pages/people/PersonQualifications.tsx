import { useState } from 'react';
import { ActionIcon, Badge, Button, Card, Drawer, Group, Modal, Select, SimpleGrid, Stack, Text, TextInput, Textarea, Title, Tooltip } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconPencil, IconPlus, IconRefresh, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import { Attachments } from '@/components/Attachments';
import { confirmDelete } from '@/components/confirm';
import { fmtDate, handleFormError, notifyError, notifySuccess } from '@/components/utils';
import { useAuth } from '@/auth/AuthContext';
import { localToday } from '@/pages/reports/presets';
import { useQualifications } from '@/components/QualificationSelect';
import { defaultExpiry, qualificationOptions, kindLabel, newRecordValues, recordBody, renewValues, stateColor, stateLabel, type QualificationRecord, type RecordValues } from './qualifications';


/**
 * One person's licences, certificates and training (0.41.0), opened from their row on the People tab: each record with how it stands, its
 * files, and Add / Renew / Edit / Delete for people who manage people. A blank expiry takes the qualification's validity, shown as it is typed.
 */
export function PersonQualifications({ person, onClose, canManage }: { person: { id: string; fullName: string } | null; onClose: () => void; canManage: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const id = person?.id;
  const key = ['employee-qualifications', id];
  const { me } = useAuth();
  // The default issue date is the organization's day, not the browser's.
  const today = () => localToday(me?.tenant.settings.timeZone);
  // A record change also changes the catalogue's "used by N people" line.
  const refresh = async () => { await qc.invalidateQueries({ queryKey: key }); await qc.invalidateQueries({ queryKey: ['qualifications'] }); };
  const { data, isFetching } = useQuery({ queryKey: key, queryFn: () => get<QualificationRecord[]>(`/employees/${id}/qualifications`), enabled: !!id });
  const { data: catalogue } = useQualifications();
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<QualificationRecord | null>(null);
  const [mode, setMode] = useState<'new' | 'renew' | 'edit'>('new');
  // Once the expiry has been typed, changing the issue date or the qualification no longer rewrites it.
  const [typedExpiry, setTypedExpiry] = useState(false);
  const form = useForm<RecordValues>({ initialValues: newRecordValues(null, today()) });
  const validityOf = (qualificationId: string | null) => catalogue?.find((q) => q.id === qualificationId)?.validityMonths;

  const open = (how: 'new' | 'renew' | 'edit', r: QualificationRecord | null) => {
    setMode(how); setEditing(how === 'edit' ? r : null); setTypedExpiry(how === 'edit');
    if (how === 'edit' && r) form.setValues({ qualificationId: r.qualificationId, number: r.number ?? '', issuedOn: r.issuedOn, expiresOn: r.expiresOn ?? '', issuedBy: r.issuedBy ?? '', notes: r.notes ?? '' });
    else if (how === 'renew' && r) form.setValues(renewValues(r, catalogue?.find((q) => q.id === r.qualificationId), today()));
    else form.setValues(newRecordValues(null, today()));
    form.clearErrors(); m.open();
  };
  const refill = (qualificationId: string | null, issuedOn: string) => {
    if (!typedExpiry) form.setFieldValue('expiresOn', defaultExpiry(issuedOn, validityOf(qualificationId)) ?? '');
  };
  const submit = form.onSubmit(async (v) => {
    // The server checks the qualification on a change too, so the record's own (disabled here) is sent back with it.
    const body = recordBody(v, editing?.rowVersion);
    try {
      if (editing) await put(`/employee-qualifications/${editing.id}`, body); else await post(`/employees/${id}/qualifications`, body);
      notifySuccess(t('common.saved')); await refresh(); m.close();
    } catch (e) { handleFormError(form, e); }
  });
  const options = qualificationOptions(catalogue, form.values.qualificationId ? [form.values.qualificationId] : []);
  const title = mode === 'edit' ? t('qual.person.editRecord') : mode === 'renew' ? t('qual.person.renewRecord') : t('qual.person.newRecord');

  return (
    <Drawer opened={!!person} onClose={onClose} position="right" size="lg" title={person ? t('qual.person.title', { name: person.fullName }) : ''}>
      <Stack>
        {canManage && <Group justify="flex-end"><Button data-help="ppl.person-qualifications.add" size="xs" leftSection={<IconPlus size={14} />} onClick={() => open('new', null)}>{t('qual.person.add')}</Button></Group>}
        {!isFetching && (data ?? []).length === 0 && <Text c="dimmed" fz="sm">{t('qual.person.empty')}</Text>}
        {(data ?? []).map((r) => (
          <Card key={r.id} withBorder p="sm">
            <Group justify="space-between" align="flex-start" wrap="nowrap">
              <Stack gap={2}>
                <Title order={6}>{r.qualificationName}</Title>
                <Text fz="xs" c="dimmed">{r.qualificationCode} · {kindLabel(r.kind, t)}{r.number && ` · ${r.number}`}</Text>
                <Text fz="xs" c="dimmed">{t('qual.person.issuedOn')}: {fmtDate(r.issuedOn)}{' · '}{t('qual.person.expiresOn')}: {r.expiresOn ? fmtDate(r.expiresOn) : t('qual.noExpiry')}</Text>
                {r.issuedBy && <Text fz="xs" c="dimmed">{t('qual.person.issuedBy')}: {r.issuedBy}</Text>}
              </Stack>
              <Stack gap={6} align="flex-end">
                <Badge color={stateColor(r.state.status)} variant="light">{stateLabel(r.state, t, fmtDate)}</Badge>
                {canManage && <Group gap={2} wrap="nowrap">
                  <Tooltip label={t('qual.person.renew')}><ActionIcon variant="subtle" aria-label={t('qual.person.renew')} onClick={() => open('renew', r)}><IconRefresh size={16} /></ActionIcon></Tooltip>
                  <Tooltip label={t('common.edit')}><ActionIcon variant="subtle" aria-label={t('common.edit')} onClick={() => open('edit', r)}><IconPencil size={16} /></ActionIcon></Tooltip>
                  <Tooltip label={t('common.delete')}><ActionIcon variant="subtle" color="red" aria-label={t('common.delete')}
                    onClick={() => confirmDelete(r.qualificationName, async () => { try { await del(`/employee-qualifications/${r.id}`); await refresh(); } catch (e) { notifyError(e); } })}>
                    <IconTrash size={16} /></ActionIcon></Tooltip>
                </Group>}
              </Stack>
            </Group>
            <Text fz="xs" fw={500} mt="xs" mb={2}>{t('qual.person.files')}</Text>
            <Attachments entityType="EmployeeQualification" entityId={r.id} canEdit={canManage} onChanged={() => void qc.invalidateQueries({ queryKey: key })} />
          </Card>
        ))}
      </Stack>
      <Modal opened={opened} onClose={m.close} title={title} size="md">
        <form onSubmit={submit}><Stack>
          <Select data-help="ppl.person-qualifications.type" label={t('qual.person.qualification')} required searchable allowDeselect={false} disabled={mode !== 'new'} data={options}
            value={form.values.qualificationId} onChange={(v) => { form.setFieldValue('qualificationId', v); refill(v, form.values.issuedOn); }} error={form.errors.qualificationId} />
          <TextInput label={t('qual.person.number')} maxLength={50} {...form.getInputProps('number')} />
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <DateInput data-help="ppl.person-qualifications.issued" label={t('qual.person.issuedOn')} required valueFormat="DD MMM YYYY" value={form.values.issuedOn || null}
              onChange={(v) => { const d = v ?? ''; form.setFieldValue('issuedOn', d); if (d) refill(form.values.qualificationId, d); }} error={form.errors.issuedOn} />
            <DateInput data-help="ppl.person-qualifications.until" label={t('qual.person.expiresOn')} description={t('qual.person.expiresHint')} clearable valueFormat="DD MMM YYYY" value={form.values.expiresOn || null}
              onChange={(v) => { setTypedExpiry(true); form.setFieldValue('expiresOn', v ?? ''); }} error={form.errors.expiresOn} />
          </SimpleGrid>
          <TextInput label={t('qual.person.issuedBy')} maxLength={200} {...form.getInputProps('issuedBy')} />
          <Textarea label={t('common.notes')} autosize maxLength={500} {...form.getInputProps('notes')} />
          <Group justify="flex-end"><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button data-help="ppl.person-qualifications.save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack></form>
      </Modal>
    </Drawer>
  );
}
