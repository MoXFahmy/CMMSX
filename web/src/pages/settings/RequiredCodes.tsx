import { Checkbox, MultiSelect, Stack, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { RequiredCodes, TenantSettings, WorkType } from '@/api/types';
import { listItems } from '@/components/listLabels';

/**
 * The codes the organization requires (0.31.0). Until it picks its own, the rule is the older "cause on breakdown work" switch,
 * so the group starts from what the server is already going by.
 */
export function effectiveRequiredCodes(s: Pick<TenantSettings, 'requiredCodes' | 'requireFailureCodeForBreakdowns'>): RequiredCodes {
  if (s.requiredCodes) return s.requiredCodes;
  const on = !!s.requireFailureCodeForBreakdowns;
  return { symptom: false, cause: on, remedy: false, workTypes: on ? ['Breakdown'] : [], whenAssetWasDown: false };
}

/** The whole object to save when one part changes (the server takes it as one). */
export const withRequiredCodes = (s: Pick<TenantSettings, 'requiredCodes' | 'requireFailureCodeForBreakdowns'>, change: Partial<RequiredCodes>): RequiredCodes =>
  ({ ...effectiveRequiredCodes(s), ...change });

/** "Required codes": which of symptom, cause and remedy, for which kinds of work, and for any work where the asset was down. */
export function RequiredCodesGroup({ value, editable, onChange }: { value: RequiredCodes; editable: boolean; onChange: (change: Partial<RequiredCodes>) => void }) {
  const { t } = useTranslation();
  return (
    <Stack gap="xs">
      <div><Text fw={500} fz="sm">{t('settings.required.title')}</Text><Text c="dimmed" fz="xs">{t('settings.required.hint')}</Text></div>
      {(['symptom', 'cause', 'remedy'] as const).map((k) => (
        <Checkbox key={k} label={t(`settings.required.${k}`)} disabled={!editable} checked={value[k]} onChange={(e) => onChange({ [k]: e.currentTarget.checked })} />
      ))}
      <MultiSelect label={t('settings.required.workTypes')} disabled={!editable} clearable data={listItems('workType', t, null, true)}
        value={value.workTypes} onChange={(v) => onChange({ workTypes: v as WorkType[] })} />
      <Checkbox label={t('settings.required.whenDown')} disabled={!editable} checked={value.whenAssetWasDown} onChange={(e) => onChange({ whenAssetWasDown: e.currentTarget.checked })} />
    </Stack>
  );
}
