import { useTranslation } from 'react-i18next';
import { StatusChip } from './StatusChip';

/** Active / Inactive for lists, schedules, users and the like: a chip with an icon and the word (running tone / neutral). */
export function ActiveChip({ active, size }: { active: boolean; size?: 'sm' | 'md' }) {
  const { t } = useTranslation();
  return <StatusChip tone={active ? 'running' : 'neutral'} label={active ? t('common.active') : t('common.inactive')} size={size} />;
}
