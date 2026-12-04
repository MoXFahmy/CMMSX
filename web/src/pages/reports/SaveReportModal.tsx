import { useState } from 'react';
import { Button, Group, Modal, MultiSelect, Stack, Text, TextInput } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { notifyError, notifySuccess } from '@/components/utils';
import { createSavedReport, presetLabel, shareRoles, type ReportChoices } from './savedReports';

/** "Save as…" on a report (0.36.0): the name, what is kept (the period or its dates, the filters, the columns) and, for a dashboard manager, the roles to share it with. */
export function SaveReportModal({ opened, onClose, reportKey, choices, columns, total, canShare }:
  { opened: boolean; onClose: () => void; reportKey: string; choices: ReportChoices; columns: string[] | null; total: number; canShare: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [name, setName] = useState('');
  const [roles, setRoles] = useState<string[]>([]);
  const { data: roleList } = useQuery({ queryKey: ['share-roles'], queryFn: shareRoles, enabled: opened && canShare });
  const save = useMutation({
    mutationFn: () => createSavedReport({ name: name.trim(), reportKey, choices, columns, sharedRoleIds: canShare ? roles : [] }),
    onSuccess: async () => { await qc.invalidateQueries({ queryKey: ['saved-reports'] }); notifySuccess(t('rep.saved.done')); setName(''); setRoles([]); onClose(); },
    onError: notifyError,
  });
  const period = choices.preset ? presetLabel(choices.preset, t) : choices.from && choices.to ? `${choices.from} – ${choices.to}` : null;
  return (
    <Modal opened={opened} onClose={onClose} title={t('rep.saved.dialogTitle')}>
      <form onSubmit={(e) => { e.preventDefault(); if (name.trim()) save.mutate(); }}>
        <Stack>
          <TextInput label={t('rep.saved.name')} placeholder={t('rep.saved.namePlaceholder')} required maxLength={80} data-autofocus value={name} onChange={(e) => setName(e.currentTarget.value)} />
          <Stack gap={2}>
            {period && <Text fz="sm" c="dimmed">{t('rep.period')}: {period}</Text>}
            <Text fz="sm" c="dimmed">{t('rep.saved.columnsLine')}: {columns ? t('rep.saved.someColumns', { shown: columns.length, total }) : t('rep.saved.allColumns')}</Text>
          </Stack>
          {canShare && (
            <MultiSelect label={t('rep.saved.shareWith')} description={t('rep.saved.shareHint')} data={(roleList ?? []).map((r) => ({ value: r.id, label: r.name }))}
              value={roles} onChange={setRoles} searchable clearable />
          )}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
            <Button type="submit" loading={save.isPending} disabled={!name.trim()}>{t('common.save')}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
