import { useState } from 'react';
import { Button, Center, Group, Stack, Text, Title } from '@mantine/core';
import { IconNetworkOff } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import { setLoaded } from '@/support';
import { clearNetworkRefused, refusedSignOut } from './settings/networks';

/**
 * The whole page, when the server says this network isn't allowed for the signed-in person (0.30.0, D8): an office user outside the
 * organization's allowed networks. The session isn't ended: "Try again" reloads (from the right network it carries on), and signing out
 * works from anywhere.
 */
export function NetworkRefusedPage() {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const signOut = async () => {
    setBusy(true);
    const plan = refusedSignOut(window.location.pathname);
    try { await post('/auth/logout'); } catch { /* the sign-in page shows whatever is left */ }
    setLoaded(undefined);
    // The technician view keeps nothing of this person's jobs on the phone once they sign out (their unsent changes stay for them).
    if (plan.wipePhone) {
      try {
        const [{ forgetUser }, store] = await Promise.all([import('@/tech/identity'), import('@/tech/store')]);
        await forgetUser({ getMeta: store.getMeta, setMeta: store.setMeta, wipeCopy: store.wipeCopy });
      } catch { /* no IndexedDB here: nothing to forget */ }
    }
    clearNetworkRefused();
    window.location.replace(plan.to);
  };
  return (
    <Center h="100vh" p="md">
      <Stack align="center" maw={460} gap="md" role="alert">
        <IconNetworkOff size={44} stroke={1.5} />
        <Title order={3} ta="center">{t('networks.refusedTitle')}</Title>
        <Text ta="center" c="dimmed">{t('networks.refusedBody')}</Text>
        <Group justify="center">
          <Button variant="default" onClick={() => window.location.reload()}>{t('networks.tryAgain')}</Button>
          <Button onClick={signOut} loading={busy}>{t('networks.signOut')}</Button>
        </Group>
      </Stack>
    </Center>
  );
}
