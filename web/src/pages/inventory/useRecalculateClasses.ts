import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { notifyError, notifySuccess } from '@/components/utils';

/** "Recalculate classes" (0.34.0), shared by the parts list and the Cycle counts tab. */
export function useRecalculateClasses() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => post('/inventory/abc/recalculate', {}),
    onSuccess: () => {
      notifySuccess(t('inv.abc.recalculated'));
      for (const key of ['parts', 'part', 'cycle-counts']) void qc.invalidateQueries({ queryKey: [key] });
    },
    onError: notifyError,
  });
}
