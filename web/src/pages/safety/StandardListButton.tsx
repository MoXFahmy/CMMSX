import { useState } from 'react';
import { Button } from '@mantine/core';
import { IconListCheck } from '@tabler/icons-react';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import type { StandardListResult } from '@/api/types';
import { notifyError, notifySuccess } from '@/components/utils';

/**
 * "Add the standard list": hazards and permit types every organization starts with (0.40.0). It adds only the codes the organization doesn't
 * have, then says how many it added.
 */
export function StandardListButton() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [busy, setBusy] = useState(false);
  const run = async () => {
    setBusy(true);
    try {
      const r = await post<StandardListResult>('/safety/standard-list');
      notifySuccess(r.hazardsAdded + r.permitTypesAdded === 0 ? t('safety.standardNone') : t('safety.standardAdded', { hazards: r.hazardsAdded, types: r.permitTypesAdded }));
      await Promise.all([qc.invalidateQueries({ queryKey: ['hazards'] }), qc.invalidateQueries({ queryKey: ['permit-types'] })]);
    } catch (e) { notifyError(e); } finally { setBusy(false); }
  };
  return <Button size="xs" variant="default" leftSection={<IconListCheck size={14} />} loading={busy} onClick={() => void run()}>{t('safety.standardList')}</Button>;
}
