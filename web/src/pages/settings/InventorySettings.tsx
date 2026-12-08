import { useEffect, useState } from 'react';
import { Button, Card, Group, NumberInput, SimpleGrid, Stack, Switch, Text, TextInput, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError, get, put } from '@/api/client';
import type { InventorySettingsValues, KeepUp, StoreItem } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { notifyError, notifySuccess } from '@/components/utils';
import { LAST_CHANGED } from './useLastChanged';

/** What the page edits: the inventory settings without the date cycle counting began, and the shipment number prefix. A field being retyped is empty ('') for a moment. */
export type InventoryDraft = Omit<InventorySettingsValues, 'cycleCountingSince' | 'dailyLines' | 'abcShareA' | 'abcShareB' | 'intervalA' | 'intervalB' | 'intervalC' | 'refurbishedRate' | 'usedRate'> & {
  abcShareA: number | ''; abcShareB: number | ''; intervalA: number | ''; intervalB: number | ''; intervalC: number | ''; refurbishedRate: number | ''; usedRate: number | '';
  dailyLines: Record<string, number | ''>; shipmentNumberPrefix: string;
};
const NUMBERS = ['abcShareA', 'abcShareB', 'intervalA', 'intervalB', 'intervalC', 'refurbishedRate', 'usedRate'] as const;
type SettingsDoc = { name: string; settings: { inventory?: InventorySettingsValues; shipmentNumberPrefix?: string } & Record<string, unknown> };

const BLANK: InventoryDraft = {
  cycleCounting: false, abcShareA: 80, abcShareB: 15, intervalA: 30, intervalB: 90, intervalC: 365,
  dailyLines: {}, trackUnitCondition: false, refurbishedRate: 80, usedRate: 50, shipmentNumberPrefix: 'TR-',
};

const draftOf = (s: SettingsDoc['settings'] | undefined): InventoryDraft => {
  const i = s?.inventory;
  return i ? { ...BLANK, ...i, dailyLines: { ...(i.dailyLines ?? {}) }, shipmentNumberPrefix: s?.shipmentNumberPrefix ?? BLANK.shipmentNumberPrefix } : { ...BLANK, shipmentNumberPrefix: s?.shipmentNumberPrefix ?? BLANK.shipmentNumberPrefix };
};

/** Settings › Inventory (0.34.0): cycle counting, ABC classes, unit condition and the shipment number. Anyone who can open Settings sees it; only settings.manage edits. */
export function InventorySettings() {
  const { can, refresh } = useAuth();
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: doc } = useQuery({ queryKey: ['settings'], queryFn: () => get<SettingsDoc>('/settings') });
  const { data: stores } = useQuery({ queryKey: ['stores'], queryFn: () => get<StoreItem[]>('/stores'), staleTime: 60_000 });
  const { data: keepUp } = useQuery({ queryKey: ['keep-up'], queryFn: () => get<KeepUp[]>('/inventory/cycle-counts/keep-up'), retry: false });
  const [draft, setDraft] = useState<InventoryDraft>(BLANK);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (doc) setDraft(draftOf(doc.settings)); }, [doc]);
  const save = async () => {
    if (!doc) return;
    if (NUMBERS.some((k) => draft[k] === '')) { notifyError(new Error(t('invSettings.fillAll'))); return; }
    setBusy(true); setErrors({});
    const { shipmentNumberPrefix, dailyLines, ...rest } = draft;
    const lines = Object.fromEntries(Object.entries(dailyLines).filter(([, n]) => n !== '' && n !== null && n !== undefined)) as Record<string, number>;
    try {
      await put('/settings', { name: doc.name, settings: { ...doc.settings, inventory: { ...doc.settings.inventory, ...rest, dailyLines: lines }, shipmentNumberPrefix } });
      notifySuccess(t('common.saved'));
      await Promise.all([qc.invalidateQueries({ queryKey: ['settings'] }), qc.invalidateQueries({ queryKey: ['keep-up'] }), qc.invalidateQueries({ queryKey: [LAST_CHANGED] }), refresh()]);
    } catch (e) {
      if (!(e instanceof ApiError) || Object.keys(e.fieldErrors).length === 0) notifyError(e);
      else {
        const mine = ([k]: [string, string]) => k.startsWith('settings.inventory.') || k === 'settings.shipmentNumberPrefix';
        setErrors(Object.fromEntries(Object.entries(e.fieldErrors).filter(mine)));
        const other = Object.entries(e.fieldErrors).filter((x) => !mine(x)).map(([, m]) => m);
        if (other.length) notifyError(new Error(other.join(' ')));
      }
    } finally { setBusy(false); }
  };
  return (
    <InventorySettingsView draft={draft} stores={(stores ?? []).filter((s) => s.isActive)} keepUp={keepUp ?? []} editable={can(P.settingsManage)} errors={errors} busy={busy}
      onChange={(patch) => setDraft((d) => ({ ...d, ...patch }))} onSave={save} />
  );
}

/** The page as it reads: every field is disabled when it is not editable, and the server's message shows beside the field it is about. */
export function InventorySettingsView({ draft, stores, keepUp, editable, errors, busy, onChange, onSave }: {
  draft: InventoryDraft; stores: { id: string; code: string; name: string }[]; keepUp: KeepUp[]; editable: boolean; errors: Record<string, string>; busy: boolean;
  onChange: (patch: Partial<InventoryDraft>) => void; onSave: () => void;
}) {
  const { t } = useTranslation();
  const disabled = !editable;
  const num = (v: string | number): number | '' => (v === '' ? '' : Number(v));
  const shareC = Math.max(0, 100 - Number(draft.abcShareA || 0) - Number(draft.abcShareB || 0));
  const err = (key: string) => errors[`settings.${key}`];
  const whole = { allowDecimal: false, allowNegative: false, disabled, hideControls: !editable } as const;
  return (
    <Stack>
      <Card>
        <Title order={5}>{t('invSettings.cycleTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="sm" maw={720}>{t('invSettings.cycleHint')}</Text>
        <Switch data-help="settings.inventory.cycle" label={t('invSettings.cycleCounting')} checked={draft.cycleCounting} disabled={disabled} onChange={(e) => onChange({ cycleCounting: e.currentTarget.checked })} />
        <Text fw={600} fz="sm" mt="md">{t('invSettings.sharesTitle')}</Text>
        <Text fz="xs" c="dimmed" mb="xs">{t('invSettings.sharesHint')}</Text>
        <SimpleGrid cols={{ base: 1, sm: 3 }}>
          <NumberInput label={t('invSettings.shareA')} suffix=" %" min={1} max={98} {...whole} value={draft.abcShareA} onChange={(v) => onChange({ abcShareA: num(v) })} error={err('inventory.abcShares')} />
          <NumberInput label={t('invSettings.shareB')} suffix=" %" min={1} max={98} {...whole} value={draft.abcShareB} onChange={(v) => onChange({ abcShareB: num(v) })} />
          <NumberInput label={t('invSettings.shareC')} suffix=" %" readOnly disabled value={shareC} />
        </SimpleGrid>
        <Text fw={600} fz="sm" mt="md">{t('invSettings.intervalsTitle')}</Text>
        <Text fz="xs" c="dimmed" mb="xs">{t('invSettings.intervalsHint')}</Text>
        <SimpleGrid cols={{ base: 1, sm: 3 }}>
          <NumberInput label={t('invSettings.intervalA')} suffix={` ${t('invSettings.days')}`} min={1} max={730} {...whole} value={draft.intervalA} onChange={(v) => onChange({ intervalA: num(v) })} error={err('inventory.intervals')} />
          <NumberInput label={t('invSettings.intervalB')} suffix={` ${t('invSettings.days')}`} min={1} max={730} {...whole} value={draft.intervalB} onChange={(v) => onChange({ intervalB: num(v) })} />
          <NumberInput label={t('invSettings.intervalC')} suffix={` ${t('invSettings.days')}`} min={1} max={730} {...whole} value={draft.intervalC} onChange={(v) => onChange({ intervalC: num(v) })} />
        </SimpleGrid>
      </Card>
      <Card>
        <Title order={5}>{t('invSettings.linesTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="sm" maw={720}>{t('invSettings.linesHint')}</Text>
        {stores.length === 0 && <Text fz="sm" c="dimmed">{t('inv.noStores')}</Text>}
        <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }}>
          {stores.map((s) => {
            const keeps = keepUp.find((k) => k.storeId === s.id)?.keepUp;
            return (
              <NumberInput key={s.id} label={`${s.code} · ${s.name}`} min={1} max={5000} placeholder={keeps === undefined ? undefined : String(keeps)} {...whole}
                description={keeps === undefined ? undefined : t('invSettings.keepsUp', { n: keeps })}
                value={draft.dailyLines[s.id] ?? ''} onChange={(v) => onChange({ dailyLines: { ...draft.dailyLines, [s.id]: num(v) } })} />
            );
          })}
        </SimpleGrid>
        {err('inventory.dailyLines') && <Text fz="sm" c="red" mt="xs">{err('inventory.dailyLines')}</Text>}
      </Card>
      <Card>
        <Title order={5}>{t('invSettings.conditionTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="sm" maw={720}>{t('invSettings.conditionHint')}</Text>
        <Switch label={t('invSettings.trackCondition')} checked={draft.trackUnitCondition} disabled={disabled} onChange={(e) => onChange({ trackUnitCondition: e.currentTarget.checked })} />
        <SimpleGrid cols={{ base: 1, sm: 3 }} mt="sm">
          <NumberInput label={t('invSettings.refurbishedRate')} suffix=" %" min={0} max={100} {...whole} value={draft.refurbishedRate} onChange={(v) => onChange({ refurbishedRate: num(v) })} error={err('inventory.rates')} />
          <NumberInput label={t('invSettings.usedRate')} suffix=" %" min={0} max={100} {...whole} value={draft.usedRate} onChange={(v) => onChange({ usedRate: num(v) })} />
        </SimpleGrid>
      </Card>
      <Card>
        <Title order={5}>{t('invSettings.shipmentTitle')}</Title>
        <Text fz="sm" c="dimmed" mb="sm" maw={720}>{t('invSettings.shipmentHint')}</Text>
        <TextInput label={t('invSettings.shipmentPrefix')} maxLength={10} w={200} disabled={disabled} value={draft.shipmentNumberPrefix}
          onChange={(e) => onChange({ shipmentNumberPrefix: e.currentTarget.value })} error={err('shipmentNumberPrefix')} />
      </Card>
      {editable && <Group><Button data-help="settings.inventory.save" loading={busy} onClick={onSave}>{t('common.save')}</Button></Group>}
    </Stack>
  );
}
