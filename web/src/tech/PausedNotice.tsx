import { Alert } from '@mantine/core';
import { IconLock } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { pausedKey } from './pause';
import { useTech } from './useTech';

/** While the subscription is read-only, or CWorks is setting the organization up (0.29.7), the phone keeps what was done and sends it later: said on the Sync page and the job. */
export function PausedNotice() {
  const { t } = useTranslation();
  const { paused, subscription } = useTech();
  if (!paused) return null;
  return <Alert color="orange" variant="light" p="xs" icon={<IconLock size={16} />} role="status">{t(pausedKey(subscription))}</Alert>;
}
