import { useState } from 'react';
import { Alert, Badge, Button, Card, Center, Grid, Group, Loader, Menu, SimpleGrid, Stack, Table, Tabs, Text, Title, ActionIcon, Anchor, Progress, Tooltip } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconAdjustments, IconArrowBackUp, IconArrowsExchange, IconBarcode, IconDots, IconEdit, IconPackageExport, IconPackageImport, IconShoppingCart, IconTrash } from '@tabler/icons-react';
import { del, get, put } from '@/api/client';
import type { AbcClass, PartDetail, StockLevelItem } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { StockTxModal, type StockTxKind } from '@/components/StockTxModal';
import { AuditTimeline } from '@/components/AuditTimeline';
import { Attachments } from '@/components/Attachments';
import { confirmDelete } from '@/components/confirm';
import { fmtDate, fmtPrice, fmtQty, notifyError, notifySuccess } from '@/components/utils';
import { TransactionsTable, abcColor } from './InventoryPage';
import { KitPanel } from './KitPanel';
import { PartSuppliers } from './PartSuppliers';
import { PartUnits, SerialTrackingModal } from './PartUnits';
import { pick } from '@/components/bilingual';
import { CodeText } from '@/components/CodeText';
import { ActiveChip } from '@/components/ActiveChip';
import { StatusChip } from '@/components/StatusChip';
import { helpFirst } from '@/help/shell/anchor';

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return <Stack gap={0}><Text fz="xs" c="dimmed" tt="uppercase" fw={600}>{label}</Text><Text fz="sm" component="div">{children ?? '—'}</Text></Stack>;
}

export function Stat({ label, value, sub, color }: { label: string; value: React.ReactNode; sub?: React.ReactNode; color?: string }) {
  return <Card p="md"><Text fz="xs" c="dimmed" tt="uppercase" fw={600}>{label}</Text><Text fz={24} fw={700} c={color} lh={1.3}>{value}</Text>{sub && <Text fz="xs" c="dimmed">{sub}</Text>}</Card>;
}

/** A stock line's ABC class (0.34.0): the badge, "set by hand" when pinned, and with Manage inventory a menu to set the class or go back to automatic. */
function LevelClass({ level, canManage, helpProps }: { level: StockLevelItem; canManage: boolean; helpProps?: { 'data-help'?: string } }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const set = async (abcClass: AbcClass | null) => {
    try {
      await put(`/inventory/stock-levels/${level.id}/abc`, { abcClass });
      notifySuccess(t('inv.abc.saved'));
      await Promise.all([qc.invalidateQueries({ queryKey: ['part'] }), qc.invalidateQueries({ queryKey: ['parts'] })]);
    } catch (e) { notifyError(e); }
  };
  const badge = level.abcClass
    ? <Tooltip label={level.abcValue != null ? t('inv.abc.useValue', { value: fmtQty(level.abcValue) }) : t('inv.abc.class')}><Badge variant="light" color={abcColor(level.abcClass)} radius="sm">{level.abcClass}</Badge></Tooltip>
    : <Text c="dimmed" fz="sm">—</Text>;
  return (
    <Group gap={6} wrap="nowrap">
      {badge}
      {level.abcClass && level.abcPinned && <Text fz="xs" c="dimmed">{t('inv.abc.byHand')}</Text>}
      {canManage && (
        <Menu position="bottom-start">
          <Menu.Target><ActionIcon {...helpProps} size="xs" variant="subtle" aria-label={t('inv.abc.setClass')}><IconEdit size={12} /></ActionIcon></Menu.Target>
          <Menu.Dropdown>
            {(['A', 'B', 'C'] as AbcClass[]).map((c) => <Menu.Item key={c} onClick={() => set(c)}>{t('inv.abc.class')} {c}</Menu.Item>)}
            {level.abcPinned && <><Menu.Divider /><Menu.Item onClick={() => set(null)}>{t('inv.abc.backToAuto')}</Menu.Item></>}
          </Menu.Dropdown>
        </Menu>
      )}
    </Group>
  );
}

export function PartDetailPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const { me, can } = useAuth();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const currency = me?.tenant.settings.currency ?? 'USD';
  const [params] = useSearchParams();
  const [tab, setTab] = useState<string | null>(params.get('tab') ?? 'stock'); // ?tab=kit opens the Kit tab (from a short kit)
  const [tx, setTx] = useState<{ kind: StockTxKind; storeId?: string } | null>(null);
  const [tracking, setTracking] = useState(false);
  const { data: p, isLoading, error } = useQuery({ queryKey: ['part', id], queryFn: () => get<PartDetail>(`/parts/${id}`) });
  if (isLoading) return <Center h={300}><Loader /></Center>;
  if (error || !p) return <Alert color="red">{(error as Error)?.message}</Alert>;
  const low = p.levels.some((l) => l.reorderQuantity > 0 && l.available <= l.reorderLevel);
  const defaults = { partId: p.id, part: { id: p.id, partNumber: p.partNumber, name: p.name } };
  // A serial part's stock moves through its units (0.24.0): only receipts (with serials) are offered by quantity.
  const serial = !!p.isSerialTracked;
  const actions: { kind: StockTxKind; icon: typeof IconPackageImport }[] = [
    { kind: 'receive', icon: IconPackageImport }, { kind: 'issue', icon: IconPackageExport }, { kind: 'return', icon: IconArrowBackUp },
    { kind: 'transfer', icon: IconArrowsExchange }, { kind: 'adjust', icon: IconAdjustments },
  ];

  return (
    <>
      <PageHeader crumbs={[{ label: t('inv.title'), to: '/inventory' }, { label: p.partNumber }]} title={pick(p.name, p.nameAr)}
        badge={<Group gap={6}>{p.isCritical && <StatusChip tone="stopped" size="md" label={t('inv.critical')} />}{p.isShelfItem && <Badge color="grape" variant="light">{t('inv.shelfLife')}</Badge>}{serial && <Badge color="indigo" variant="light">{t('units.serialTracked')}</Badge>}
          {!p.isActive && <ActiveChip active={false} />}{low && <StatusChip tone="warning" size="md" label={t('inv.atReorder')} />}</Group>}
        subtitle={<><CodeText>{p.partNumber}</CodeText>{p.groupName && ` · ${p.groupName}`}{p.manufacturer && ` · ${p.manufacturer}`}{p.manufacturerPartNumber && ` ${p.manufacturerPartNumber}`}</>}
        actions={<>
          {can(P.inventoryTransact) && <>
            {!serial && <Button leftSection={<IconPackageExport size={16} />} onClick={() => setTx({ kind: 'issue' })}>{t('inv.tx.issue')}</Button>}
            <Button variant={serial ? 'filled' : 'default'} leftSection={<IconPackageImport size={16} />} onClick={() => setTx({ kind: 'receive' })}>{t('inv.tx.receive')}</Button>
          </>}
          <Menu position="bottom-end">
            <Menu.Target><ActionIcon data-help="inv.part-page.actions" variant="default" size="lg" aria-label={t('common.actions')}><IconDots size={16} /></ActionIcon></Menu.Target>
            <Menu.Dropdown>
              {can(P.inventoryTransact) && !serial && actions.filter((a) => a.kind !== 'issue' && a.kind !== 'receive').map((a) =>
                <Menu.Item key={a.kind} leftSection={<a.icon size={16} />} onClick={() => setTx({ kind: a.kind })}>{t(`inv.tx.${a.kind}`)}</Menu.Item>)}
              {can(P.purchasingCreate) && <Menu.Item leftSection={<IconShoppingCart size={16} />} component={Link} to={`/purchasing/orders/new?partId=${p.id}`}>{t('inv.orderPart')}</Menu.Item>}
              {can(P.inventoryManage) && <>
                <Menu.Divider />
                <Menu.Item data-help="inv.part-page.edit" leftSection={<IconEdit size={16} />} component={Link} to={`/inventory/parts/${p.id}/edit`}>{t('common.edit')}</Menu.Item>
                <Menu.Item leftSection={<IconBarcode size={16} />} onClick={() => setTracking(true)}>{t('units.serialTracking')}</Menu.Item>
                <Menu.Item color="red" leftSection={<IconTrash size={16} />} onClick={() => confirmDelete(p.partNumber, async () => {
                  try { await del(`/parts/${p.id}`); await qc.invalidateQueries({ queryKey: ['parts'] }); navigate('/inventory'); } catch (e) { notifyError(e); } })}>{t('common.delete')}</Menu.Item>
              </>}
            </Menu.Dropdown>
          </Menu>
        </>} />
      <SimpleGrid cols={{ base: 2, md: 5 }} mb="lg">
        <Stat label={t('inv.onHand')} value={`${fmtQty(p.onHand)} ${p.unitOfMeasure}`} color={p.onHand <= 0 ? 'red' : low ? 'orange' : undefined} sub={t('inv.inStores', { count: p.levels.length })} />
        <Stat label={t('plan.available')} value={`${fmtQty(p.available)} ${p.unitOfMeasure}`} color={p.available < 0 ? 'red' : undefined}
          sub={p.reserved > 0 ? t('inv.reservedSub', { qty: fmtQty(p.reserved) }) : undefined} />
        <Stat label={t('inv.onOrder')} value={fmtQty(p.onOrder)} sub={p.leadTimeDays ? t('inv.leadTime', { days: p.leadTimeDays }) : undefined} />
        <Stat label={t('inv.avgCost')} value={fmtPrice(p.averageCost, currency)} sub={p.lastPurchasePrice !== undefined && p.lastPurchasePrice !== null ? t('inv.lastPrice', { price: fmtPrice(p.lastPurchasePrice, currency) }) : undefined} />
        <Stat label={t('inv.stockValue')} value={fmtPrice(p.stockValue, currency)} />
      </SimpleGrid>
      <Tabs value={tab} onChange={setTab} keepMounted={false}>
        <Tabs.List mb="md">
          <Tabs.Tab data-help="inv.part-page.tab-levels" value="stock">{t('inv.stockLevels')}</Tabs.Tab>
          {serial && <Tabs.Tab data-help="inv.part-page.tab-units" value="units">{t('units.tab')}</Tabs.Tab>}
          {!serial && !p.isShelfItem && <Tabs.Tab data-help="inv.part-page.tab-kits" value="kit">{t('kits.tab')}</Tabs.Tab>}
          <Tabs.Tab value="suppliers">{t('catalogue.title')}</Tabs.Tab>
          <Tabs.Tab data-help="inv.part-page.tab-transactions" value="history">{t('inv.tabs.transactions')}</Tabs.Tab>
          <Tabs.Tab value="details">{t('common.details')}</Tabs.Tab>
          <Tabs.Tab value="files">{t('wo.files')}</Tabs.Tab>
          <Tabs.Tab value="audit">{t('audit.title')}</Tabs.Tab>
        </Tabs.List>
        <Tabs.Panel value="stock">
          <Card data-help="inv.part-page.levels" p={0}>
            <Table.ScrollContainer minWidth={720}>
              <Table verticalSpacing="sm" highlightOnHover>
                <Table.Thead><Table.Tr>
                  <Table.Th>{t('inv.store')}</Table.Th><Table.Th>{t('inv.bin')}</Table.Th><Table.Th>{t('inv.abc.class')}</Table.Th><Table.Th>{t('inv.abc.nextCount')}</Table.Th><Table.Th ta="end">{t('inv.onHand')}</Table.Th>
                  <Table.Th ta="end">{t('plan.reserved')}</Table.Th><Table.Th ta="end">{t('plan.available')}</Table.Th>
                  <Table.Th ta="end">{t('inv.min')}</Table.Th><Table.Th ta="end">{t('inv.reorderAt')}</Table.Th><Table.Th ta="end">{t('inv.max')}</Table.Th><Table.Th ta="end">{t('inv.reorderQty')}</Table.Th><Table.Th w={160} />
                </Table.Tr></Table.Thead>
                <Table.Tbody>
                  {p.levels.length === 0 && <Table.Tr><Table.Td colSpan={12}><Text c="dimmed" ta="center" py="md">{t('inv.noLevels')}</Text></Table.Td></Table.Tr>}
                  {p.levels.map((l, i) => {
                    const atReorder = l.reorderQuantity > 0 && l.available <= l.reorderLevel;
                    const pct = l.maxLevel > 0 ? Math.min(100, (l.quantityOnHand / l.maxLevel) * 100) : 0;
                    return (
                      <Table.Tr key={l.id}>
                        <Table.Td><Text fz="sm" fw={600}>{l.storeCode}</Text><Text fz="xs" c="dimmed">{l.storeName}</Text></Table.Td>
                        <Table.Td>{l.bin ?? '—'}</Table.Td>
                        <Table.Td><LevelClass level={l} canManage={can(P.inventoryManage)} helpProps={helpFirst(i, 'inv.part-page.abc')} /></Table.Td>
                        <Table.Td>{l.nextCountOn ? fmtDate(l.nextCountOn) : '—'}</Table.Td>
                        <Table.Td ta="end"><Text fz="sm" fw={600} c={l.quantityOnHand <= 0 ? 'red' : atReorder ? 'orange' : undefined}>{fmtQty(l.quantityOnHand)}</Text>
                          {l.maxLevel > 0 && <Tooltip label={`${Math.round(pct)}% of max`}><Progress value={pct} size={4} mt={4} color={atReorder ? 'orange' : 'teal'} /></Tooltip>}</Table.Td>
                        <Table.Td ta="end">{l.reserved > 0 ? fmtQty(l.reserved) : '—'}</Table.Td>
                        <Table.Td ta="end"><Text fz="sm" c={l.available < 0 ? 'red' : undefined}>{fmtQty(l.available)}</Text></Table.Td>
                        <Table.Td ta="end">{fmtQty(l.minLevel)}</Table.Td><Table.Td ta="end">{fmtQty(l.reorderLevel)}</Table.Td><Table.Td ta="end">{fmtQty(l.maxLevel)}</Table.Td><Table.Td ta="end">{fmtQty(l.reorderQuantity)}</Table.Td>
                        <Table.Td ta="end">{can(P.inventoryTransact) && <Group gap={4} justify="flex-end" wrap="nowrap">
                          {!serial && <Button {...helpFirst(i, 'inv.part-page.issue')} size="compact-xs" variant="light" onClick={() => setTx({ kind: 'issue', storeId: l.storeId })}>{t('inv.issueShort')}</Button>}
                          <Button {...helpFirst(i, 'inv.part-page.receive')} size="compact-xs" variant="default" onClick={() => setTx({ kind: 'receive', storeId: l.storeId })}>{t('inv.receiveShort')}</Button></Group>}</Table.Td>
                      </Table.Tr>
                    );
                  })}
                </Table.Tbody>
              </Table>
            </Table.ScrollContainer>
          </Card>
          {(p.inTransit ?? []).length > 0 && (
            <Card mt="md">
              <Text fw={600} mb="xs">{t('inv.inTransit')}</Text>
              <Stack gap={4}>{(p.inTransit ?? []).map((x) => <Text key={x.toStoreId} fz="sm">{t('inv.inTransitTo', { qty: fmtQty(x.quantity), unit: p.unitOfMeasure, store: x.code ?? '—' })}</Text>)}</Stack>
            </Card>
          )}
          {p.reservedFor.length > 0 && (
            <Card p={0} mt="md">
              <Text fw={600} p="md" pb={0}>{t('inv.reservedFor')}</Text>
              <Table.ScrollContainer minWidth={560}>
                <Table verticalSpacing={6} mt="xs">
                  <Table.Thead><Table.Tr><Table.Th>{t('inv.workOrder')}</Table.Th><Table.Th>{t('inv.store')}</Table.Th><Table.Th ta="end">{t('plan.reserved')}</Table.Th>
                    <Table.Th ta="end">{t('plan.short')}</Table.Th><Table.Th>{t('wo.dueDate')}</Table.Th></Table.Tr></Table.Thead>
                  <Table.Tbody>
                    {p.reservedFor.map((r) => (
                      <Table.Tr key={`${r.workOrderId}-${r.storeCode}`}>
                        <Table.Td><Anchor component={Link} to={`/work-orders/${r.workOrderId}`} fz="sm" fw={600}>{r.workOrderNumber}</Anchor><Text fz="xs" c="dimmed" lineClamp={1}>{r.title}</Text></Table.Td>
                        <Table.Td>{r.storeCode}</Table.Td><Table.Td ta="end">{fmtQty(r.reserved)}</Table.Td>
                        <Table.Td ta="end">{r.short > 0 ? <Text fz="sm" fw={600} c="red">{fmtQty(r.short)}</Text> : '—'}</Table.Td>
                        <Table.Td>{r.dueDate ? fmtDate(r.dueDate) : '—'}</Table.Td>
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </Table.ScrollContainer>
            </Card>
          )}
          {p.isShelfItem && (
            <Card p={0} mt="md">
              <Title order={5} p="md">{t('inv.batches')}</Title>
              <Table verticalSpacing="xs">
                <Table.Thead><Table.Tr><Table.Th>{t('inv.batch')}</Table.Th><Table.Th>{t('inv.store')}</Table.Th><Table.Th ta="end">{t('inv.quantity')}</Table.Th><Table.Th>{t('inv.expiry')}</Table.Th></Table.Tr></Table.Thead>
                <Table.Tbody>
                  {p.batches.length === 0 && <Table.Tr><Table.Td colSpan={4}><Text c="dimmed" fz="sm">{t('common.noRecords')}</Text></Table.Td></Table.Tr>}
                  {p.batches.map((b) => {
                    const expired = b.expiry && b.expiry < new Date().toISOString().slice(0, 10);
                    return <Table.Tr key={`${b.storeId}-${b.batchNumber}`}><Table.Td fw={600}>{b.batchNumber}</Table.Td><Table.Td>{p.levels.find((l) => l.storeId === b.storeId)?.storeCode}</Table.Td>
                      <Table.Td ta="end">{fmtQty(b.quantity)}</Table.Td><Table.Td c={expired ? 'red' : undefined}>{fmtDate(b.expiry)}{expired && ` · ${t('inv.expired')}`}</Table.Td></Table.Tr>;
                  })}
                </Table.Tbody>
              </Table>
            </Card>
          )}
        </Tabs.Panel>
        {serial && <Tabs.Panel value="units"><PartUnits part={p} /></Tabs.Panel>}
        {!serial && !p.isShelfItem && <Tabs.Panel value="kit"><KitPanel partId={p.id} unit={p.unitOfMeasure} /></Tabs.Panel>}
        <Tabs.Panel value="suppliers"><PartSuppliers partId={p.id} unit={p.unitOfMeasure} /></Tabs.Panel>
        <Tabs.Panel value="history"><TransactionsTable partId={p.id} /></Tabs.Panel>
        <Tabs.Panel value="details">
          <Grid>
            <Grid.Col span={{ base: 12, md: 8 }}>
              <Card>
                <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="lg" verticalSpacing="md">
                  <Field label={t('inv.partNumber')}>{p.partNumber}</Field>
                  <Field label={t('inv.unit')}>{p.unitOfMeasure}</Field>
                  <Field label={t('inv.group')}>{p.groupName}</Field>
                  <Field label={t('inv.manufacturer')}>{p.manufacturer}</Field>
                  <Field label={t('inv.mfrPartNumber')}>{p.manufacturerPartNumber}</Field>
                  <Field label={t('inv.barcode')}>{p.barcode}</Field>
                  <Field label={t('inv.standardPrice')}>{fmtPrice(p.standardPrice, currency)}</Field>
                  <Field label={t('inv.preferredSupplier')}>{p.preferredSupplier?.name}</Field>
                  <Field label={t('inv.leadTimeLabel')}>{p.leadTimeDays ? t('inv.days', { count: p.leadTimeDays }) : null}</Field>
                  <Field label={t('inv.allowNegative')}>{p.allowNegativeStock ? t('common.yes') : t('common.no')}</Field>
                  <Field label={t('units.serialTracked')}>{serial ? t('common.yes') : t('common.no')}</Field>
                  {serial && <Field label={t('units.lifeMonths')}>{p.unitLifeMonths ?? null}</Field>}
                  {p.legacyRef && <Field label={t('assets.legacyRef')}>{p.legacyRef}</Field>}
                </SimpleGrid>
                {p.specification && <><Text fz="xs" c="dimmed" tt="uppercase" fw={600} mt="lg">{t('inv.specification')}</Text><Text fz="sm" style={{ whiteSpace: 'pre-wrap' }}>{p.specification}</Text></>}
                {p.notes && <><Text fz="xs" c="dimmed" tt="uppercase" fw={600} mt="lg">{t('common.notes')}</Text><Text fz="sm" style={{ whiteSpace: 'pre-wrap' }}>{p.notes}</Text></>}
              </Card>
            </Grid.Col>
            <Grid.Col span={{ base: 12, md: 4 }}>
              <Card>
                <Text fw={600} mb="xs">{t('inv.alternates')}</Text>
                {p.alternates.length === 0 ? <Text fz="sm" c="dimmed">{t('inv.noAlternates')}</Text>
                  : <Stack gap={4}>{p.alternates.map((a) => <Anchor key={a.id} component={Link} to={`/inventory/parts/${a.id}`} fz="sm">{a.partNumber} · {a.name}</Anchor>)}</Stack>}
              </Card>
              <Card mt="md">
                <Text fw={600} mb="xs">{t('assetParts.usedOn')}</Text>
                {(p.usedOn ?? []).length === 0 ? <Text fz="sm" c="dimmed">{t('assetParts.usedOnNone')}</Text>
                  : <Stack gap={6}>{p.usedOn.map((u) => (
                      <div key={u.assetId}>
                        <Anchor component={Link} to={`/assets/${u.assetId}`} fz="sm">{u.assetNumber} · {u.assetName}</Anchor>
                        <Text fz="xs" c="dimmed">{fmtQty(u.quantity)} {p.unitOfMeasure}{u.note ? ` · ${u.note}` : ''}</Text>
                      </div>
                    ))}</Stack>}
              </Card>
            </Grid.Col>
          </Grid>
        </Tabs.Panel>
        <Tabs.Panel value="files"><Card><Attachments entityType="Part" entityId={p.id} canEdit={can(P.inventoryManage)} /></Card></Tabs.Panel>
        <Tabs.Panel value="audit"><Card><AuditTimeline entityType="Part" entityId={p.id} /></Card></Tabs.Panel>
      </Tabs>
      {tracking && <SerialTrackingModal part={p} onClose={() => setTracking(false)} />}
      {tx && <StockTxModal kind={tx.kind} opened onClose={() => setTx(null)} defaults={{ ...defaults, storeId: tx.storeId ?? (p.levels.length === 1 ? p.levels[0].storeId : null) }} />}
    </>
  );
}
