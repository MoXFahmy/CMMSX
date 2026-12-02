import { useState } from 'react';
import { Alert, Button } from '@mantine/core';
import { IconHeadset } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { notifyError } from '@/components/utils';
import { supportStrip, type Support } from '@/support';

/** Where Leave takes the operator: back to the client's page in the console. */
export const leavePath = (clientId: string) => `/operator/clients/${clientId}`;

/** What Leave does: ends the visit and returns to the client's page in the console (the client the server names, else the visit's own). */
export async function leaveVisit(support: Support, deps: { post: typeof post; assign: (url: string) => void } = { post, assign: (u) => window.location.assign(u) }): Promise<void> {
  const { clientId } = await deps.post<{ clientId: string }>('/auth/support/leave');
  deps.assign(leavePath(clientId || support.clientId));
}

/**
 * The CWorks operator's strip (0.30.1), on every page of the client's app while they are in it as CWorks support: where they are, and Leave,
 * which ends the visit and returns to the client's page in the console.
 */
export function SupportStrip({ support, mb = 'md' }: { support: Support; mb?: string }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const leave = async () => {
    setBusy(true);
    try {
      await leaveVisit(support);
    } catch (e) { setBusy(false); notifyError(e); }
  };
  return (
    <Alert color="violet" variant="filled" icon={<IconHeadset size={18} />} mb={mb} role="status"
      title={undefined}>
      <span style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 8 }}>
        <span>{supportStrip(support, t)}</span>
        <Button size="compact-sm" variant="white" color="violet" loading={busy} onClick={leave}>{t('support.leave')}</Button>
      </span>
    </Alert>
  );
}
