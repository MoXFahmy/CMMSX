import { useState } from 'react';
import { Button, Modal, NumberInput, Select, Stack, Text } from '@mantine/core';
import { DateInput } from '@mantine/dates';
import { useTranslation } from 'react-i18next';
import { toIsoDate } from '@/components/utils';
import { PartSearch } from './PartSearch';
import { requestStores } from './stock';
import { useTech } from './useTech';
import type { StockPart, TechJob } from './types';

/** "Request parts" (0.34.0): choose a part (search or scan), a quantity and, if wanted, the date it is needed by; queued like any change, offline too. */
export function RequestParts({ job, opened, onClose, onSend }: { job: TechJob; opened: boolean; onClose: () => void; onSend: (payload: { partId: string; storeId: string | null; quantity: number; neededBy?: string }) => void }) {
  const { t } = useTranslation();
  const { stock } = useTech();
  const [picked, setPicked] = useState<StockPart | null>(null);
  const [store, setStore] = useState<string | null>(null);
  const [qty, setQty] = useState<number | ''>(1);
  const [by, setBy] = useState<string | null>(null); // 'YYYY-MM-DD' as picked (Mantine 8)
  const where = picked ? requestStores(job, stock, picked.id) : null;
  const storeId = where ? (where.fixed ? where.storeId : store ?? where.storeId) : null;
  const close = () => { setPicked(null); setStore(null); setQty(1); setBy(null); onClose(); };
  return (
    <Modal opened={opened} onClose={close} title={t('techStock.requestParts')}>
      {!picked || !where ? <PartSearch onPick={(p) => { setPicked(p); setStore(null); }} autoFocus /> : (
        <Stack data-help="tech.parts.request">
          <Text fw={600}>{picked.partNumber} · {picked.name}</Text>
          <Select label={t('techStock.store')} data={where.options.map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={storeId} onChange={setStore} disabled={where.fixed} allowDeselect={false}
            description={where.fixed ? t('techStock.requestStoreFixed') : undefined} />
          <NumberInput data-help="tech.parts.qty" label={`${t('techStock.quantity')} (${picked.unitOfMeasure})`} min={0.001} decimalScale={3} value={qty} onChange={(v) => setQty(v === '' ? '' : Number(v))} data-autofocus />
          <DateInput data-help="tech.parts.needed-by" label={t('techStock.neededBy')} description={t('techStock.neededByHint')} value={by} onChange={setBy} clearable minDate={new Date()} valueFormat="DD MMM YYYY" />
          <Button data-help="tech.parts.request-send" disabled={!storeId || qty === '' || Number(qty) <= 0}
            onClick={() => { onSend({ partId: picked.id, storeId, quantity: Number(qty), ...(by ? { neededBy: toIsoDate(by)! } : {}) }); close(); }}>{t('techStock.sendRequest')}</Button>
          <Button variant="subtle" onClick={() => setPicked(null)}>{t('common.cancel')}</Button>
        </Stack>
      )}
    </Modal>
  );
}
