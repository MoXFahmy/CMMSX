import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { LinkedModesRow } from '@/api/types';
import { LookupTable } from '@/components/LookupTable';
import { linkedModesLine } from '@/pages/fmea/fmea';

/** Settings › Cause codes: the lookup list, with the failure modes each code is linked to on a line under its name (0.39.0). */
export function CausesSettings({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const { data: linked } = useQuery({ queryKey: ['failure-codes-linked-modes'], queryFn: () => get<LinkedModesRow[]>('/failure-codes/linked-modes') });
  return <LookupTable path="/failure-codes" bilingual="causes" title={t('settings.causes')} newLabel={t('settings.newCause')} editable={editable} extra={(x) => linkedModesLine(linked, x.id)}
    newHelp={{ 'data-help': 'settings.causes.new' }} saveHelp={{ 'data-help': 'settings.causes.save' }} />;
}
