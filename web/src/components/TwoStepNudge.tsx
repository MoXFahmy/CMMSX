import { useState } from 'react';
import { Alert, Anchor, Group } from '@mantine/core';
import { IconShieldLock } from '@tabler/icons-react';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { useAuth } from '@/auth/AuthContext';
import { showNudge } from '@/pages/settings/twoStepRule';

/** The weekly note to administrators while nobody is required to use two-step (0.30.0). Dismissing it keeps it quiet for 7 days. */
export function TwoStepNudge() {
  const { t } = useTranslation();
  const { me, refresh } = useAuth();
  const [dismissed, setDismissed] = useState(false);
  if (!showNudge(me, dismissed)) return null;
  const dismiss = async () => {
    setDismissed(true);
    try { await post('/auth/me/two-step/nudge-seen'); await refresh(); } catch { /* the note simply shows again next time */ }
  };
  return (
    <Alert color="blue" variant="light" icon={<IconShieldLock size={18} />} mb="md" withCloseButton closeButtonLabel={t('twoStep.nudgeDismiss')} onClose={dismiss} role="status">
      <Group gap="xs">
        {t('twoStep.nudge')}
        <Anchor component={Link} to="/settings/security" onClick={dismiss}>{t('twoStep.nudgeLink')}</Anchor>
      </Group>
    </Alert>
  );
}
