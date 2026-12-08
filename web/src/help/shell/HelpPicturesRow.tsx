import { Button, Group, Stack, Text } from '@mantine/core';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Lang } from '../types';
import { OFFLINE_EVENT, offlineState, saveDataOn, type OfflineState } from './offlineState';

type RowProps = {
  /** The last count (offlineState), or null before any download. */
  state: OfflineState | null;
  /** Data Saver is on: no pictures are downloaded, and the row says so. */
  saveData: boolean;
  /** Download now; left out while offline. */
  onDownload?: () => void;
  busy?: boolean;
};

/**
 * The Sync page's "Help pictures on this phone: 12 of 40 (1.5 MB)" with Download now (spec §7); "Data Saver is on, so pictures are not
 * downloaded." in place of the button while Data Saver is on. Plain props: it reads nothing of the browser while rendering.
 */
export function HelpPicturesRow({ state, saveData, onDownload, busy = false }: RowProps) {
  const { t } = useTranslation();
  const mb = state ? (state.bytes / 1048576).toFixed(1) : '0';
  return (
    <Stack gap={2} data-help="tech.sync.help-pictures">
      <Group justify="space-between" wrap="nowrap" gap="sm">
        <Text fz="sm">{state && state.total > 0 ? t('help.pictures.row', { have: state.have, total: state.total, mb }) : t('help.pictures.none')}</Text>
        {!saveData && onDownload && <Button size="xs" variant="default" loading={busy} onClick={onDownload} style={{ flexShrink: 0 }}>{t('help.pictures.download')}</Button>}
      </Group>
      {saveData && <Text fz="xs" c="dimmed">{t('help.pictures.saveData')}</Text>}
    </Stack>
  );
}

/**
 * The row's state for `lang`: the count from localStorage and Data Saver, both read after the first render and the count again whenever the
 * pictures were brought up to date (OFFLINE_EVENT); `download` runs the picture download, which loads with help (D2).
 */
export function useHelpPictures(lang: Lang): { state: OfflineState | null; saveData: boolean; busy: boolean; download: () => void } {
  const [state, setState] = useState<OfflineState | null>(null);
  const [saveData, setSaveData] = useState(false);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    const read = () => {
      try {
        setState(offlineState(lang, window.localStorage));
      } catch {
        setState(null); // no localStorage at all
      }
    };
    read();
    setSaveData(saveDataOn(navigator));
    window.addEventListener(OFFLINE_EVENT, read);
    return () => window.removeEventListener(OFFLINE_EVENT, read);
  }, [lang]);
  const download = useCallback(() => {
    setBusy(true);
    void import('@/help/tech/offline').then((m) => m.syncHelpPicturesNow(lang)).catch(() => { /* the count stays as it was */ }).finally(() => setBusy(false));
  }, [lang]);
  return { state, saveData, busy, download };
}
