import { useState, type ReactNode } from 'react';
import { ActionIcon, Badge, Button, Card, Checkbox, ColorInput, Group, Modal, Select, SimpleGrid, Stack, Text, TextInput, Title } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconEdit, IconPlus, IconTrash } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { Lookup } from '@/api/types';
import { confirmDelete } from './confirm';
import { handleFormError, notifyError, notifySuccess } from './utils';
import { TranslateButton } from './TranslateButton';
import type { TranslationList } from './translations';
import { ActiveChip } from './ActiveChip';
import { helpFirst } from '@/help/shell/anchor';

/** The lists whose items can be catch-all (0.31.0): a code like "Other" that tells a supervisor nothing. */
export const supportsCatchAll = (path: string) => path === '/symptoms' || path === '/failure-codes' || path === '/remedies';

/** What a save sends: with kinds the whole form (minus the tick); otherwise the plain fields, and isCatchAll only for the lists that support it. */
export function lookupBody(v: { code: string; name: string; nameAr: string; color: string; isActive: boolean; kind: string; isCatchAll: boolean },
  o: { kinds: boolean; bilingual: boolean; catchAll: boolean }) {
  const { isCatchAll, ...rest } = v;
  if (o.kinds) return rest;
  return { code: v.code, name: v.name, color: v.color, isActive: v.isActive, ...(o.bilingual ? { nameAr: v.nameAr } : {}), ...(o.catchAll ? { isCatchAll } : {}) };
}

/** CRUD table for simple code/name lookups (trades, failure codes); with kinds, each item also has one of them (availability types, 0.19.0). */
/** <c>bilingual</c> (0.28.0): the list has Arabic names — an Arabic column and field, and the AI drafts button. */
/** <c>extra</c> (0.39.0): a line under each name (the failure modes a cause code is linked to). */
export function LookupTable({ path, title, newLabel, editable, withColor, kinds, bilingual, extra, newHelp, saveHelp }: {
  path: string; title: string; newLabel: string; editable: boolean; withColor?: boolean; kinds?: { value: string; label: string }[]; bilingual?: TranslationList;
  extra?: (row: Lookup) => ReactNode;
  /** The help anchors of the new and save buttons, when a screen built on this table names its own (0.44.0); each is an object with one data-help key. */
  newHelp?: { 'data-help'?: string }; saveHelp?: { 'data-help'?: string };
}) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const key = [path.replace('/', '')];
  const { data, isFetching } = useQuery({ queryKey: key, queryFn: () => get<Lookup[]>(path) });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<Lookup | null>(null);
  const firstKind = kinds?.[0]?.value ?? '';
  const catchAll = supportsCatchAll(path);
  const form = useForm({ initialValues: { code: '', name: '', nameAr: '', color: '#228be6', isActive: true, kind: firstKind, isCatchAll: false } });
  const open = (x: Lookup | null) => {
    setEditing(x);
    form.setValues(x ? { code: x.code, name: x.name, nameAr: x.nameAr ?? '', color: x.color ?? '#228be6', isActive: x.isActive, kind: x.kind ?? firstKind, isCatchAll: !!x.isCatchAll } : { code: '', name: '', nameAr: '', color: '#228be6', isActive: true, kind: firstKind, isCatchAll: false });
    form.clearErrors(); m.open();
  };
  const submit = form.onSubmit(async (v) => {
    const body = lookupBody(v, { kinds: !!kinds, bilingual: !!bilingual, catchAll });
    try { if (editing) await put(`${path}/${editing.id}`, body); else await post(path, body); notifySuccess(t('common.saved')); await qc.invalidateQueries({ queryKey: key }); m.close(); }
    catch (e) { handleFormError(form, e); }
  });
  return (
    <Card p={0}>
      <Group justify="space-between" p="md"><Title order={5}>{title}</Title><Group gap="xs">{bilingual && <TranslateButton list={bilingual} refresh={[key]} />}{editable && <Button {...(newHelp ?? { 'data-help': 'settings.lookup.new' })} size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{newLabel}</Button>}</Group></Group>
      <DataTable minHeight={150} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')} columns={[
        { accessor: 'code', title: t('common.code'), width: 120 },
        { accessor: 'name', title: t('common.name'), render: (x, i) => {
          const more = extra?.(x);
          return <Stack {...helpFirst(i, 'settings.lookup.first')} gap={0}><Group gap={8}>{withColor && <span style={{ width: 10, height: 10, borderRadius: 5, background: x.color ?? '#adb5bd', display: 'inline-block' }} />}{x.name}</Group>{more ? <Text fz="xs" c="dimmed">{more}</Text> : null}</Stack>;
        } },
        { accessor: 'nameAr', title: t('bilingual.nameAr'), hidden: !bilingual, render: (x) => <Text fz="sm" dir="rtl">{x.nameAr}</Text> },
        { accessor: 'kind', title: t('availability.kind'), width: 150, hidden: !kinds, render: (x) => kinds?.find((k) => k.value === x.kind)?.label ?? x.kind },
        { accessor: 'isCatchAll', title: t('settings.catchAll'), width: 110, hidden: !catchAll, render: (x) => (x.isCatchAll ? <Badge variant="light" color="orange">{t('settings.catchAll')}</Badge> : null) },
        { accessor: 'isActive', title: t('common.status'), width: 110, render: (x) => <ActiveChip active={!!x.isActive} /> },
        { accessor: 'actions', title: '', width: 90, hidden: !editable, render: (x) => (
          <Group gap={4} justify="flex-end" wrap="nowrap">
            <ActionIcon variant="subtle" onClick={() => open(x)} aria-label={t('common.edit')}><IconEdit size={16} /></ActionIcon>
            <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => confirmDelete(x.name, async () => { try { await del(`${path}/${x.id}`); await qc.invalidateQueries({ queryKey: key }); } catch (e) { notifyError(e); } })}><IconTrash size={16} /></ActionIcon>
          </Group>) },
      ]} />
      <Modal opened={opened} onClose={m.close} title={editing ? t('common.edit') : newLabel}>
        <form onSubmit={submit}><Stack>
          <SimpleGrid cols={3}><TextInput data-help="settings.lookup.code" label={t('common.code')} required {...form.getInputProps('code')} /><TextInput data-help="settings.lookup.name" label={t('common.name')} required style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} /></SimpleGrid>
          {bilingual && <TextInput label={t('bilingual.nameAr')} dir="rtl" maxLength={200} {...form.getInputProps('nameAr')} />}
          {withColor && <ColorInput label={t('settings.color')} {...form.getInputProps('color')} />}
          {kinds && <Select label={t('availability.kind')} data={kinds} allowDeselect={false} {...form.getInputProps('kind')} />}
          {catchAll && <Checkbox label={t('settings.catchAll')} description={t('settings.catchAllHint')} {...form.getInputProps('isCatchAll', { type: 'checkbox' })} />}
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="flex-end"><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button {...(saveHelp ?? { 'data-help': 'settings.lookup.save' })} type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
        </Stack></form>
      </Modal>
    </Card>
  );
}
