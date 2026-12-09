import { useEffect, useRef, useState } from 'react';
import { Button, Card, Group, NumberInput, Stack, Switch, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, put } from '@/api/client';
import type { TenantSettings } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { notifyError, notifySuccess } from '@/components/utils';
import { LAST_CHANGED } from './useLastChanged';

type Doc = { name: string; slug?: string; settings: TenantSettings };
export type MapsDraft = { on: boolean; checkIn: boolean; checkInRadiusM: number | '' };

const MIN = 50;
const MAX = 2000;
const DEFAULT: MapsDraft = { on: false, checkIn: false, checkInRadiusM: 200 };

/** Null when the distance is allowed (a whole number of metres from 50 to 2,000); else true, for the message. */
export function radiusProblem(v: number | ''): true | null {
  return typeof v === 'number' && Number.isInteger(v) && v >= MIN && v <= MAX ? null : true;
}

const fromSettings = (s: TenantSettings | undefined): MapsDraft => ({ ...DEFAULT, ...(s?.maps ?? {}) });

/** Fresh settings arrived: follow them while the card is untouched (the draft is what was last loaded); keep what was typed otherwise. */
export function reconcileDraft(draft: MapsDraft, loaded: MapsDraft, incoming: MapsDraft): MapsDraft {
  const same = draft.on === loaded.on && draft.checkIn === loaded.checkIn && draft.checkInRadiusM === loaded.checkInRadiusM;
  return same ? incoming : draft;
}

/** The body to save: the settings just read with only `maps` replaced. */
export function mapsBody(fresh: { name: string; settings: Partial<TenantSettings> }, draft: { on: boolean; checkIn: boolean; checkInRadiusM: number }) {
  return { name: fresh.name, settings: { ...fresh.settings, maps: { on: draft.on, checkIn: draft.checkIn, checkInRadiusM: draft.checkInRadiusM } } };
}

export function MapsSettingsView({ draft, editable, busy, onChange, onSave }: {
  draft: MapsDraft; editable: boolean; busy: boolean; onChange: (d: MapsDraft) => void; onSave: () => void;
}) {
  const { t } = useTranslation();
  const bad = radiusProblem(draft.checkInRadiusM);
  return (
    <Card>
      <Stack>
        <Title order={5}>{t('mapsSettings.title')}</Title>
        <Switch data-help="settings.maps.on" label={t('mapsSettings.show')} description={t('mapsSettings.showHint')} disabled={!editable}
          checked={draft.on} onChange={(e) => onChange({ ...draft, on: e.currentTarget.checked })} />
        <Switch label={t('mapsSettings.checkIn')} description={t('mapsSettings.checkInHint')} disabled={!editable}
          checked={draft.checkIn} onChange={(e) => onChange({ ...draft, checkIn: e.currentTarget.checked })} />
        <NumberInput label={t('mapsSettings.radius')} min={MIN} max={MAX} step={10} allowDecimal={false} clampBehavior="none" w={220} disabled={!editable}
          value={draft.checkInRadiusM} error={bad ? t('mapsSettings.radiusRange') : undefined}
          onChange={(v) => onChange({ ...draft, checkInRadiusM: typeof v === 'number' ? v : '' })}
          onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (editable && !bad && !busy) onSave(); } }} />
        {editable && <Group><Button type="button" loading={busy} disabled={!!bad} onClick={onSave}>{t('common.save')}</Button></Group>}
      </Stack>
    </Card>
  );
}

/** Settings › Organization › Maps. Hidden while the server has no map style. Saves on its own: the form around it is the Organization form. */
export function MapsSettings() {
  const { me, can, refresh } = useAuth();
  const qc = useQueryClient();
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['settings'], queryFn: () => get<Doc>('/settings') });
  const [draft, setDraft] = useState<MapsDraft>(() => fromSettings(data?.settings));
  const loaded = useRef<MapsDraft>(fromSettings(data?.settings));
  useEffect(() => {
    if (!data) return;
    const incoming = fromSettings(data.settings);
    const prev = loaded.current; // read now: the updater may run after the ref is replaced
    setDraft((d) => reconcileDraft(d, prev, incoming));
    loaded.current = incoming;
  }, [data]);
  const save = useMutation({
    mutationFn: async () => {
      const fresh = await get<Doc>('/settings');
      await put('/settings', mapsBody(fresh, { ...draft, checkInRadiusM: Number(draft.checkInRadiusM) }));
    },
    onSuccess: async () => {
      notifySuccess(t('common.saved'));
      await refresh();
      await qc.invalidateQueries({ queryKey: ['settings'] });
      await qc.invalidateQueries({ queryKey: [LAST_CHANGED] });
    },
    onError: notifyError,
  });
  if (!me?.maps) return null;
  return <MapsSettingsView draft={draft} editable={can(P.settingsManage)} busy={save.isPending} onChange={setDraft} onSave={() => save.mutate()} />;
}
