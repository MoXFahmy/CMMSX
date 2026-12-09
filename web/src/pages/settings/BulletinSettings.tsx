import { useState } from 'react';
import { ActionIcon, Badge, Button, Card, Group, Modal, MultiSelect, Pagination, Select, Stack, Switch, Table, Text, Textarea, TextInput, Title, Tooltip } from '@mantine/core';
import { DateTimePicker } from '@mantine/dates';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconEdit, IconLock, IconPinned, IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { Paged } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { confirmDelete } from '@/components/confirm';
import { useHierarchy } from '@/components/LocationPicker';
import { pickerToIso, postState, toPickerValue, type BulletinInput, type ManagedPost, type PostState } from '@/components/bulletin';
import { dateTimeFormat, fmtDateTime, handleFormError, notifyError, notifySuccess } from '@/components/utils';

const PAGE_SIZE = 25;
const STATE_COLOR: Record<PostState, string> = { live: 'green', coming: 'blue', ended: 'gray' };

type Form = { title: string; body: string; siteId: string | null; roleIds: string[]; startsAt: string | null; endsAt: string | null; pinned: boolean };
const blank = (): Form => ({ title: '', body: '', siteId: null, roleIds: [], startsAt: toPickerValue(new Date().toISOString()), endsAt: null, pinned: false });

/** Settings › Bulletin board (0.36.0): the posts people with "bulletin.manage" put up for everyone, a site or some roles. */
export function BulletinSettings() {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const qc = useQueryClient();
  const { data: h } = useHierarchy();
  const [page, setPage] = useState(1);
  const { data } = useQuery({ queryKey: ['bulletin-all', page], queryFn: () => get<Paged<ManagedPost>>('/bulletin/all', { page, pageSize: PAGE_SIZE }) });
  const { data: roles } = useQuery({ queryKey: ['bulletin-roles'], queryFn: () => get<{ id: string; name: string }[]>('/bulletin/roles') });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<ManagedPost | null>(null);
  const form = useForm<Form>({ initialValues: blank() });
  const roleName = (id: string) => roles?.find((r) => r.id === id)?.name ?? t('bulletin.roleGone');
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: ['bulletin-all'] }), qc.invalidateQueries({ queryKey: ['bulletin'] })]);
  const open = (p: ManagedPost | null) => {
    setEditing(p); form.clearErrors();
    form.setValues(p ? { title: p.title, body: p.body, siteId: p.siteId, roleIds: p.roleIds, startsAt: toPickerValue(p.startsAt), endsAt: toPickerValue(p.endsAt), pinned: p.pinned } : blank());
    m.open();
  };
  const submit = form.onSubmit(async (v) => {
    const body: BulletinInput = { title: v.title, body: v.body, siteId: v.siteId, roleIds: v.roleIds, startsAt: pickerToIso(v.startsAt), endsAt: pickerToIso(v.endsAt), pinned: v.pinned };
    try {
      if (editing) await put(`/bulletin/${editing.id}`, body); else await post('/bulletin', body);
      notifySuccess(t('common.saved')); await refresh(); m.close();
    } catch (e) { handleFormError(form, e); }
  });
  const rows = data?.items ?? [];
  const pages = data ? Math.max(1, Math.ceil(data.total / PAGE_SIZE)) : 1;
  // A role the post already holds stays in the list even if it was deleted since (the server lets such a post be edited).
  const roleOptions = [
    ...(roles ?? []).map((r) => ({ value: r.id, label: r.name })),
    ...form.values.roleIds.filter((id) => !roles?.some((r) => r.id === id)).map((id) => ({ value: id, label: t('bulletin.roleGone') })),
  ];
  return (
    <Card>
      <Group justify="space-between" mb="xs" wrap="wrap">
        <div><Title order={5}>{t('bulletin.title')}</Title><Text fz="sm" c="dimmed">{t('bulletin.hint')}</Text></div>
        <Button data-help="settings.bulletin.new" size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{t('bulletin.new')}</Button>
      </Group>
      <Table.ScrollContainer minWidth={640}>
        <Table striped>
          <Table.Thead><Table.Tr>
            <Table.Th>{t('bulletin.postTitle')}</Table.Th><Table.Th>{t('bulletin.for')}</Table.Th><Table.Th>{t('bulletin.shows')}</Table.Th><Table.Th>{t('bulletin.postedBy')}</Table.Th><Table.Th />
          </Table.Tr></Table.Thead>
          <Table.Tbody>
            {rows.length === 0 && <Table.Tr><Table.Td colSpan={5}><Text fz="sm" c="dimmed">{t('bulletin.none')}</Text></Table.Td></Table.Tr>}
            {rows.map((p) => {
              const state = postState(p);
              return (
                <Table.Tr key={p.id}>
                  <Table.Td>
                    <Group gap={6} wrap="nowrap">
                      {p.pinned && <IconPinned size={14} aria-label={t('bulletin.pinned')} />}
                      <Text fz="sm" fw={600} lineClamp={1} dir="auto">{p.title}</Text>
                    </Group>
                  </Table.Td>
                  <Table.Td>
                    <Text fz="sm">{p.siteName ?? t('bulletin.everyone')}</Text>
                    <Text fz="xs" c="dimmed">{p.roleIds.length === 0 ? t('bulletin.allRoles') : p.roleIds.map(roleName).join(', ')}</Text>
                  </Table.Td>
                  <Table.Td>
                    <Badge size="sm" variant="light" color={STATE_COLOR[state]}>{t(`bulletin.state.${state}`)}</Badge>
                    <Text fz="xs" c="dimmed">{fmtDateTime(p.startsAt)} → {p.endsAt ? fmtDateTime(p.endsAt) : t('bulletin.noEnd')}</Text>
                  </Table.Td>
                  <Table.Td><Text fz="sm">{p.createdByName ?? '—'}</Text></Table.Td>
                  <Table.Td>
                    {p.canEdit ? (
                      <Group gap={4} justify="flex-end" wrap="nowrap">
                        <ActionIcon variant="subtle" aria-label={t('common.edit')} onClick={() => open(p)}><IconEdit size={16} /></ActionIcon>
                        <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => confirmDelete(p.title, async () => {
                          try { await del(`/bulletin/${p.id}`); await refresh(); } catch (e) { notifyError(e); } })}><IconTrash size={16} /></ActionIcon>
                      </Group>
                    ) : (
                      <Group justify="flex-end"><Tooltip label={t('bulletin.everyoneLocked')}><IconLock size={16} aria-label={t('bulletin.everyoneLocked')} /></Tooltip></Group>
                    )}
                  </Table.Td>
                </Table.Tr>
              );
            })}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {pages > 1 && <Group justify="center" mt="md"><Pagination total={pages} value={page} onChange={setPage} size="sm" /></Group>}
      <Modal opened={opened} onClose={m.close} title={editing ? t('bulletin.edit') : t('bulletin.new')} size="lg">
        <form onSubmit={submit}><Stack>
          <TextInput data-help="settings.bulletin.title" label={t('bulletin.postTitle')} required maxLength={120} {...form.getInputProps('title')} />
          <Textarea data-help="settings.bulletin.body" label={t('bulletin.body')} description={t('bulletin.bodyHint')} required autosize minRows={4} maxRows={12} maxLength={2000}
            rightSection={<Text fz="xs" c="dimmed" style={{ alignSelf: 'flex-end', padding: 4 }}>{form.values.body.length}/2000</Text>} {...form.getInputProps('body')} />
          <Select label={terms.site} placeholder={t('bulletin.everyone')} description={t('bulletin.siteHint')} clearable
            data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))} {...form.getInputProps('siteId')} />
          <MultiSelect data-help="settings.bulletin.roles" label={t('bulletin.roles')} placeholder={t('bulletin.allRoles')} description={t('bulletin.rolesHint')} searchable clearable
            data={roleOptions} {...form.getInputProps('roleIds')} />
          <Group grow align="flex-start">
            <DateTimePicker label={t('bulletin.starts')} valueFormat={dateTimeFormat()} {...form.getInputProps('startsAt')} />
            <DateTimePicker label={t('bulletin.ends')} placeholder={t('bulletin.noEnd')} valueFormat={dateTimeFormat()} clearable {...form.getInputProps('endsAt')} />
          </Group>
          <Switch label={t('bulletin.pin')} description={t('bulletin.pinHint')} {...form.getInputProps('pinned', { type: 'checkbox' })} />
          <Group justify="flex-end"><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button data-help="settings.bulletin.save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack></form>
      </Modal>
    </Card>
  );
}
