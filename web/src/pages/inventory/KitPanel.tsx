import { useEffect, useState } from 'react';
import { DateInput } from '@mantine/dates';
import { ActionIcon, Alert, Anchor, Badge, Button, Card, Group, List, Modal, NumberInput, Select, Stack, Table, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconTrash } from '@tabler/icons-react';
import { ApiError, get, post, put } from '@/api/client';
import { useAuth, P } from '@/auth/AuthContext';
import { PartPicker, useStores } from '@/components/PartPicker';
import { helpFirst } from '@/help/shell/anchor';
import { fmtDate, fmtPrice, fmtQty, notifyError, notifySuccess, toIsoDate } from '@/components/utils';

export type KitComponentRow = { partId: string; partNumber: string; name: string; unit: string; quantityPerKit: number; averageCost: number };
export type KitHistoryRow = { reference?: string | null; date: string; storeCode: string; kind: 'assemble' | 'break'; kits: number; kitUnitCost: number };
/** A part's kit definition (0.34.0): what goes into it, the kits it goes into, and every assembly and break. */
export type KitInfo = {
  isKit: boolean; components: KitComponentRow[]; usedIn: { kitPartId: string; partNumber: string; name: string }[]; history: KitHistoryRow[];
};
type KitReserved = { title: string; reserved: { workOrderId: string; workOrderNumber: string; title?: string; moreShort: number; partNumber: string }[] };

/** The cost of one kit: each part's quantity times its average cost. */
export function kitTotal(components: { quantityPerKit: number; averageCost: number }[]): number {
  return components.reduce((sum, c) => sum + c.quantityPerKit * c.averageCost, 0);
}

/** The Kit tab of a part. Assembling and breaking need inventory.transact; making a part a kit or changing its parts needs inventory.manage. */
export function KitPanel({ partId, unit }: { partId: string; unit: string }) {
  const { me, can } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const { data: kit } = useQuery({ queryKey: ['kit', partId], queryFn: () => get<KitInfo>(`/inventory/parts/${partId}/kit`) });
  const [dialog, setDialog] = useState<'edit' | 'assemble' | 'break' | null>(null);
  if (!kit) return null;
  return (
    <>
      <KitPanelView kit={kit} unit={unit} currency={currency} canManage={can(P.inventoryManage)} canTransact={can(P.inventoryTransact)}
        onEdit={() => setDialog('edit')} onAssemble={() => setDialog('assemble')} onBreak={() => setDialog('break')} />
      {dialog === 'edit' && <KitEditor partId={partId} kit={kit} currency={currency} onClose={() => setDialog(null)} />}
      {(dialog === 'assemble' || dialog === 'break') && <KitMoveModal partId={partId} kind={dialog} kit={kit} currency={currency} onClose={() => setDialog(null)} />}
    </>
  );
}

/** The tab as it reads, with the buttons each permission gives. */
export function KitPanelView({ kit, unit, currency, canManage, canTransact, onEdit, onAssemble, onBreak }: {
  kit: KitInfo; unit: string; currency: string; canManage: boolean; canTransact: boolean; onEdit: () => void; onAssemble: () => void; onBreak: () => void;
}) {
  const { t } = useTranslation();
  const fmt = (n: number) => fmtPrice(n, currency);
  return (
    <Stack>
      <Card p={0}>
        <Group justify="space-between" p="md" wrap="wrap">
          <div>
            <Group gap="xs"><Title order={5}>{t('kits.title')}</Title>{kit.isKit && <Badge variant="light" color="teal">{t('kits.isKit')}</Badge>}</Group>
            <Text fz="sm" c="dimmed" maw={720}>{kit.isKit ? t('kits.hint') : t('kits.notKit')}</Text>
          </div>
          <Group gap="xs">
            {kit.isKit && canTransact && <Button data-help="inv.kits.assemble" size="xs" onClick={onAssemble}>{t('kits.assemble')}</Button>}
            {kit.isKit && canTransact && <Button size="xs" variant="default" onClick={onBreak}>{t('kits.break')}</Button>}
            {canManage && <Button data-help="inv.kits.make" size="xs" variant="default" onClick={onEdit}>{kit.isKit ? t('kits.edit') : t('kits.makeKit')}</Button>}
          </Group>
        </Group>
        {kit.isKit && (
          <Table.ScrollContainer minWidth={560}>
            <Table verticalSpacing="xs">
              <Table.Thead><Table.Tr>
                <Table.Th>{t('inv.part')}</Table.Th><Table.Th ta="end">{t('kits.perKit')}</Table.Th><Table.Th ta="end">{t('inv.avgCost')}</Table.Th><Table.Th ta="end">{t('kits.lineCost')}</Table.Th>
              </Table.Tr></Table.Thead>
              <Table.Tbody>
                {kit.components.length === 0 && <Table.Tr><Table.Td colSpan={4}><Text c="dimmed" fz="sm" ta="center">{t('kits.noParts')}</Text></Table.Td></Table.Tr>}
                {kit.components.map((c) => (
                  <Table.Tr key={c.partId}>
                    <Table.Td><Anchor component={Link} to={`/inventory/parts/${c.partId}`} fz="sm" fw={600}>{c.partNumber}</Anchor><Text fz="xs" c="dimmed" lineClamp={1}>{c.name}</Text></Table.Td>
                    <Table.Td ta="end">{fmtQty(c.quantityPerKit)} {c.unit}</Table.Td>
                    <Table.Td ta="end">{fmt(c.averageCost)}</Table.Td>
                    <Table.Td ta="end">{fmt(c.quantityPerKit * c.averageCost)}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
              {kit.components.length > 0 && (
                <Table.Tfoot><Table.Tr>
                  <Table.Td colSpan={3} ta="end" fw={600}>{t('kits.costOfOne')} ({unit})</Table.Td><Table.Td ta="end" fw={600}>{fmt(kitTotal(kit.components))}</Table.Td>
                </Table.Tr></Table.Tfoot>
              )}
            </Table>
          </Table.ScrollContainer>
        )}
      </Card>
      {kit.usedIn.length > 0 && (
        <Card>
          <Text fw={600} mb="xs">{t('kits.usedIn')}</Text>
          <Stack gap={4}>{kit.usedIn.map((k) => <Anchor key={k.kitPartId} component={Link} to={`/inventory/parts/${k.kitPartId}`} fz="sm">{k.partNumber} · {k.name}</Anchor>)}</Stack>
        </Card>
      )}
      {(kit.isKit || kit.history.length > 0) && (
        <Card p={0}>
          <Title order={5} p="md" pb={0}>{t('kits.assemblies')}</Title>
          <Table.ScrollContainer minWidth={520}>
            <Table verticalSpacing="xs" mt="xs">
              <Table.Thead><Table.Tr>
                <Table.Th>{t('inv.date')}</Table.Th><Table.Th>{t('inv.store')}</Table.Th><Table.Th>{t('common.type')}</Table.Th>
                <Table.Th ta="end">{t('kits.kits')}</Table.Th><Table.Th ta="end">{t('kits.unitCost')}</Table.Th><Table.Th>{t('inv.reference')}</Table.Th>
              </Table.Tr></Table.Thead>
              <Table.Tbody>
                {kit.history.length === 0 && <Table.Tr><Table.Td colSpan={6}><Text c="dimmed" fz="sm" ta="center">{t('kits.noAssemblies')}</Text></Table.Td></Table.Tr>}
                {kit.history.map((h, i) => (
                  <Table.Tr key={`${h.reference ?? ''}-${h.kind}-${i}`}>
                    <Table.Td>{fmtDate(h.date)}</Table.Td><Table.Td>{h.storeCode}</Table.Td><Table.Td>{t(h.kind === 'assemble' ? 'kits.assembled' : 'kits.broken')}</Table.Td>
                    <Table.Td ta="end">{fmtQty(h.kits)}</Table.Td><Table.Td ta="end">{fmt(h.kitUnitCost)}</Table.Td><Table.Td>{h.reference ?? '—'}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        </Card>
      )}
    </Stack>
  );
}

type Line = { key: number; partId: string | null; part: { id: string; partNumber: string; name: string } | null; quantity: number | ''; averageCost: number };

/** Makes a part a kit, or changes what goes into it (or turns it back into an ordinary part). */
function KitEditor({ partId, kit, currency, onClose }: { partId: string; kit: KitInfo; currency: string; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [lines, setLines] = useState<Line[]>(() => kit.components.map((c, i) => ({ key: i, partId: c.partId, part: { id: c.partId, partNumber: c.partNumber, name: c.name }, quantity: c.quantityPerKit, averageCost: c.averageCost })));
  const [next, setNext] = useState(kit.components.length);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const change = (key: number, patch: Partial<Line>) => setLines((ls) => ls.map((l) => (l.key === key ? { ...l, ...patch } : l)));
  const filled = lines.filter((l) => l.partId && l.quantity !== '' && Number(l.quantity) > 0);
  const send = async (isKit: boolean) => {
    setBusy(true); setError(null);
    try {
      await put(`/inventory/parts/${partId}/kit`, { isKit, components: isKit ? filled.map((l) => ({ partId: l.partId, quantityPerKit: Number(l.quantity) })) : [] });
      notifySuccess(t('common.saved'));
      await Promise.all([qc.invalidateQueries({ queryKey: ['kit'] }), qc.invalidateQueries({ queryKey: ['part'] }), qc.invalidateQueries({ queryKey: ['parts'] })]);
      onClose();
    } catch (e) { setError((e as Error).message); } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={kit.isKit ? t('kits.edit') : t('kits.makeKit')} size="lg">
      <Stack>
        <Text fz="sm" c="dimmed">{t('kits.editHint')}</Text>
        {lines.map((l, li) => (
          <Group key={l.key} align="flex-end" wrap="nowrap">
            <div style={{ flex: 1 }}>
              {/* The help anchor is on the newest line, the one Add a part has just made (guide inv-kits). */}
              <PartPicker value={l.partId} label={t('inv.part')} withStock={false} initial={l.part} helpProps={helpFirst(lines.length - 1 - li, 'inv.kits.part')}
                onChange={(id, part) => change(l.key, { partId: id, part: part ? { id: part.id, partNumber: part.partNumber, name: part.name } : null, averageCost: part?.averageCost ?? 0 })} />
            </div>
            <NumberInput {...helpFirst(li, 'inv.kits.per-kit')} label={t('kits.perKit')} w={120} min={0} decimalScale={3} value={l.quantity} onChange={(v) => change(l.key, { quantity: v === '' ? '' : Number(v) })} />
            <ActionIcon variant="subtle" color="red" mb={4} aria-label={t('common.delete')} onClick={() => setLines((ls) => ls.filter((x) => x.key !== l.key))}><IconTrash size={16} /></ActionIcon>
          </Group>
        ))}
        <Group><Button data-help="inv.kits.add-part" size="xs" variant="default" leftSection={<IconPlus size={14} />} onClick={() => { setLines((ls) => [...ls, { key: next, partId: null, part: null, quantity: 1, averageCost: 0 }]); setNext(next + 1); }}>{t('kits.addPart')}</Button></Group>
        <Text fz="sm">{t('kits.costOfOne')}: <b>{fmtPrice(kitTotal(filled.map((l) => ({ quantityPerKit: Number(l.quantity), averageCost: l.averageCost }))), currency)}</b></Text>
        {error && <Alert color="red" p="xs">{error}</Alert>}
        <Group justify="space-between">
          <div>{kit.isKit && <Button variant="subtle" color="red" loading={busy} onClick={() => send(false)}>{t('kits.stopKit')}</Button>}</div>
          <Group><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="inv.kits.save" loading={busy} disabled={filled.length === 0} onClick={() => send(true)}>{t('common.save')}</Button></Group>
        </Group>
      </Stack>
    </Modal>
  );
}

/** The fields of the assemble and break dialogs: the store, how many kits, and the date (today at most). */
export function KitMoveFields({ stores, storeId, kits, date, onStore, onKits, onDate }: {
  stores: { id: string; code: string; name: string }[]; storeId: string | null; kits: number | ''; date: Date | string | null;
  onStore: (v: string | null) => void; onKits: (v: number | '') => void; onDate: (v: Date | string | null) => void;
}) {
  const { t } = useTranslation();
  return (
    <>
      <Select label={t('inv.store')} required data={stores.map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))} value={storeId} onChange={onStore} />
      <NumberInput data-help="inv.kits.how-many" label={t('kits.howMany')} required min={1} allowDecimal={false} value={kits} onChange={(v) => onKits(v === '' ? '' : Number(v))} />
      <DateInput label={t('inv.date')} required maxDate={new Date()} valueFormat="DD MMM YYYY" value={date} onChange={onDate} />
    </>
  );
}

/** Assemble (parts out of a store, kits in) or break (kits out, parts back): the store, how many kits, and the cost of one kit before it is done. */
function KitMoveModal({ partId, kind, kit, currency, onClose }: { partId: string; kind: 'assemble' | 'break'; kit: KitInfo; currency: string; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: stores } = useStores();
  const [storeId, setStoreId] = useState<string | null>(null);
  const [kits, setKits] = useState<number | ''>(1);
  const [date, setDate] = useState<Date | string | null>(new Date());
  const [reserved, setReserved] = useState<KitReserved | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { setReserved(null); }, [storeId, kits, date]);
  const send = async () => {
    if (!storeId || kits === '') return;
    setBusy(true); setError(null);
    try {
      await post(`/inventory/parts/${partId}/${kind}`, { storeId, kits, date: toIsoDate(date), ...(kind === 'assemble' ? { confirm: reserved !== null } : {}) });
      notifySuccess(t(kind === 'assemble' ? 'kits.assembledDone' : 'kits.brokenDone'));
      await Promise.all(['kit', 'part', 'parts', 'stock-tx', 'stores', 'part-lookup'].map((k) => qc.invalidateQueries({ queryKey: [k] })));
      onClose();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409 && Array.isArray((e.body as KitReserved | undefined)?.reserved)) setReserved(e.body as KitReserved);
      else if (e instanceof ApiError) setError(e.message); else notifyError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal opened onClose={onClose} title={t(kind === 'assemble' ? 'kits.assemble' : 'kits.break')}>
      <Stack>
        <Text fz="sm" c="dimmed">{t(kind === 'assemble' ? 'kits.assembleHint' : 'kits.breakHint')}</Text>
        <KitMoveFields stores={(stores ?? []).filter((s) => s.isActive)} storeId={storeId} kits={kits} date={date} onStore={setStoreId} onKits={setKits} onDate={setDate} />
        <Text fz="sm">{t('kits.costOfOne')}: <b>{fmtPrice(kitTotal(kit.components), currency)}</b></Text>
        {reserved && (
          <Alert color="orange" title={t('plan.reservedTitle')}>
            <Text fz="sm">{t('plan.reservedBody')}</Text>
            <List size="sm" mt={4}>
              {reserved.reserved.map((r) => <List.Item key={`${r.workOrderId}-${r.partNumber}`}>{r.workOrderNumber}{r.title ? ` · ${r.title}` : ''} — {r.partNumber}: {t('kits.moreShort', { qty: fmtQty(r.moreShort) })}</List.Item>)}
            </List>
          </Alert>
        )}
        {error && <Alert color="red" p="xs">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button loading={busy} disabled={!storeId || kits === ''} color={reserved ? 'orange' : undefined} onClick={send}>{reserved ? t('kits.makeAnyway') : t(kind === 'assemble' ? 'kits.assemble' : 'kits.break')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
