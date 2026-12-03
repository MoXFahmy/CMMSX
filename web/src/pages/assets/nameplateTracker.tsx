import { useEffect, useRef, useSyncExternalStore } from 'react';
import { Anchor } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { getBackground } from '@/api/client';
import type { NameplateReadingView } from '@/api/types';
import { isWorking, pollEvery } from '@/components/nameplate/review';

/**
 * Nameplate readings the person left while they were still being read (0.32.0): watched while the app is open, so a notice can say when one
 * is ready. Kept in memory only; a reload forgets them (the asset's banner still shows a waiting reading).
 */
export type TrackedReading = { id: string; assetId: string; label: string };

let tracked: TrackedReading[] = [];
const listeners = new Set<() => void>();
const changed = () => listeners.forEach((l) => l());
const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };
const snapshot = () => tracked;

/** Watch a reading after its dialog closes. */
export function trackReading(r: TrackedReading) {
  if (tracked.some((x) => x.id === r.id)) return;
  tracked = [...tracked, r];
  changed();
}

/** Stop watching: its dialog is showing it again, or it is done. */
export function untrackReading(id: string) {
  if (!tracked.some((x) => x.id === id)) return;
  tracked = tracked.filter((x) => x.id !== id);
  changed();
}

/** One reading, asked about every 3 s while it is queued or being read (a timer's read, not the person's). */
export function useNameplateReading(id: string | null | undefined) {
  return useQuery({
    queryKey: ['nameplate-reading', id ?? ''],
    queryFn: () => getBackground<NameplateReadingView>(`/nameplate-readings/${id}`),
    enabled: !!id,
    refetchInterval: (q) => pollEvery(q.state.data, q.state.error),
  });
}

/** Mounted once in the app's layout: one watcher per tracked reading. */
export function NameplateTracker() {
  const list = useSyncExternalStore(subscribe, snapshot);
  const navigate = useNavigate();
  return <>{list.map((r) => <Watch key={r.id} reading={r} open={(href) => navigate(href)} />)}</>;
}

/** Waits for one reading to finish; then a notice linking to its asset (ready or failed), and it stops watching. */
function Watch({ reading, open }: { reading: TrackedReading; open: (href: string) => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data, error } = useNameplateReading(reading.id);
  const status = (error as { status?: number } | null)?.status;
  const gone = status === 404 || status === 403;
  const done = gone || (!!data && !isWorking(data.status));
  const fired = useRef(false);

  useEffect(() => {
    if (!done || fired.current) return;
    fired.current = true;
    if (!gone && (data?.status === 'Ready' || data?.status === 'Failed')) {
      const id = `nameplate-${reading.id}`;
      const href = `/assets/${reading.assetId}`;
      const ready = data.status === 'Ready';
      notifications.show({
        id, color: ready ? 'teal' : 'orange', autoClose: false,
        message: (
          <Anchor href={href} size="sm" onClick={(e) => { e.preventDefault(); notifications.hide(id); open(href); }}>
            {t(ready ? 'nameplate.readyToCheck' : 'nameplate.failedNotice', { asset: reading.label })}
          </Anchor>
        ),
      });
    }
    void qc.invalidateQueries({ queryKey: ['nameplate-readings', reading.assetId] });
    void qc.invalidateQueries({ queryKey: ['ai-status'] });
    untrackReading(reading.id);
  }, [done, gone, data, reading, open, qc, t]);

  return null;
}
