import { Stack } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { MapView } from '@/map/MapView';

/**
 * 0.42.0: the Map page, loaded on demand (App.tsx's first lazy route). For now its title and the map filling the page; Task 13 adds the
 * layers, the list and the actions.
 */
export default function MapPage() {
  const { t } = useTranslation();
  const { me } = useAuth();
  return (
    <Stack gap="md" mih={480} h="calc(100dvh - 56px - 2 * var(--mantine-spacing-lg))">
      <PageHeader title={t('map.title')} />
      <div style={{ flex: 1, minHeight: 0 }}>
        <MapView styleUrl={me?.maps?.styleUrl || null} />
      </div>
    </Stack>
  );
}
