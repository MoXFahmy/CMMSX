import { Alert } from '@mantine/core';
import { IconLock } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { useTech } from './useTech';

/** While the subscription is read-only the phone keeps what was done and sends it after renewal (0.29.4): said on the Sync page and the job. */
export function PausedNotice() {
  const { t } = useTranslation();
  const { paused } = useTech();
  if (!paused) return null;
  return <Alert color="orange" variant="light" p="xs" icon={<IconLock size={16} />} role="status">{t('subscription.paused')}</Alert>;
}
