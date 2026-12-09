import { useState, type ReactNode } from 'react';
import { ActionIcon, Alert, Anchor, Badge, Button, Card, Center, Group, Loader, Stack, Table, Text, Title, Tooltip, VisuallyHidden, type ButtonProps } from '@mantine/core';
import { IconLock, IconPlus, IconShieldCheck, IconSparkles, IconTrash } from '@tabler/icons-react';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { del, get, post } from '@/api/client';
import type { PlanItemInput, WorkOrderDetail, WorkOrderSafety } from '@/api/types';
import { aiOn, useAiStatus } from '@/components/aiStatus';
import { confirmAction, confirmDelete } from '@/components/confirm';
import { StatusChip } from '@/components/StatusChip';
import { useOrgTime } from '@/components/zoned';
import { notifyError, notifySuccess, notifyWarning } from '@/components/utils';
import { enumLabel } from '@/pages/safety/safety';
import { HazardAdder, PointAdder, TypeAdder } from '@/pages/safety/PlanPanel';
import { SuggestDialog } from '@/pages/safety/SuggestDialog';
import { LockDialog, SignOffDialog, type LockMove } from './LockDialogs';
import { RequestPermitDialog } from './RequestPermitDialog';
import { addWarns, canLockAgain, canRemove, isLivePermit, lockState, lockTone, needsSignOff, nextLockAction, permitShown, permitTone, whyBlocked } from './safetyTab';

let describedBy = 0;

/**
 * A move button the permit and lock gate can switch off (0.40.0): with reasons it is disabled and its tooltip lists them, one line each. The same lines are
 * on the page for a screen reader (a disabled button gets no focus, so a tooltip alone would never be read).
 */
export function GatedButton({ lines, children, onClick, ...rest }: ButtonProps & { lines: string[]; onClick: () => void; children: ReactNode }) {
  const [id] = useState(() => `gate-${++describedBy}`);
  if (lines.length === 0) return <Button onClick={onClick} {...rest}>{children}</Button>;
  return (
    <Tooltip multiline maw={420} label={<Stack gap={4}>{lines.map((l) => <Text key={l} fz="xs">{l}</Text>)}</Stack>}>
      <span>
        <Button disabled aria-describedby={id} {...rest}>{children}</Button>
        <VisuallyHidden id={id}>{lines.join(' ')}</VisuallyHidden>
      </span>
    </Tooltip>
  );
}

/** The Safety tab when its answer could not be read: the reason and a way to ask again (never a blank tab). */
export function SafetyTabFailed({ message, onRetry }: { message: string; onRetry: () => void }) {
  const { t } = useTranslation();
  return (
    <Alert color="red" variant="light" title={t('safety.wo.loadFailed')} maw={1000}>
      <Stack gap="xs"><Text fz="sm">{message}</Text><div><Button size="xs" variant="default" onClick={onRetry}>{t('safety.wo.tryAgain')}</Button></div></Stack>
    </Alert>
  );
}

/**
 * The work order's Safety tab (0.40.0; this file is not named SafetyTab because a case-insensitive disk would read that as safetyTab.ts): the permits it requires with their permits and "Request permit"; its isolation points with the state of each
 * lock and the moves (put on, check, take off, sign off); its hazards with the checklist step each one became; "Add from the plan" and the pickers to
 * add items; and why it can't start or be completed yet. Everyone who can see the work order reads it; <c>canExec</c> (workorders.execute) requests
 * permits and moves locks, <c>canEdit</c> (workorders.edit) adds items, <c>canManage</c> (permits.manage) removes them.
 */
export function SafetyTab({ w, canExec, canEdit, canManage, onChange, onShowSteps }: {
  w: WorkOrderDetail; canExec: boolean; canEdit: boolean; canManage: boolean; onChange: () => Promise<void>; onShowSteps: () => void;
}) {
  const { t } = useTranslation();
  const { at: fmtDateTime } = useOrgTime();
  const { data: ai } = useAiStatus();
  const key = ['work-order-safety', w.id];
  const { data, error, refetch } = useQuery({ queryKey: key, queryFn: () => get<WorkOrderSafety>(`/work-orders/${w.id}/safety`) });
  const [request, setRequest] = useState<{ typeId?: string; label?: string } | null>(null);
  const [lock, setLock] = useState<{ id: string; move: LockMove } | null>(null);
  const [signing, setSigning] = useState(false);
  const [suggest, setSuggest] = useState(false);
  const open = w.status !== 'Closed' && w.status !== 'Cancelled';
  const lockable = w.status === 'Open' || w.status === 'InProgress' || w.status === 'OnHold';
  // Everything on this screen and the work order itself (a hold, a gate) change together.
  const reload = async () => { await onChange(); };

  if (!data) return error ? <SafetyTabFailed message={error.message} onRetry={() => void refetch()} /> : <Center h={120}><Loader size="sm" /></Center>;
  const now = new Date();
  const held = [...data.hazards.map((h) => ({ hazardId: h.hazardId, permitTypeId: null, isolationPointId: null })),
    ...data.requirements.map((r) => ({ hazardId: null, permitTypeId: r.permitTypeId, isolationPointId: null })),
    ...data.isolations.map((i) => ({ hazardId: null, permitTypeId: null, isolationPointId: i.isolationPointId }))];
  const lockRow = lock ? data.isolations.find((i) => i.id === lock.id) : undefined;

  const doAdd = async (input: PlanItemInput) => {
    try {
      const r = await post<{ held?: boolean }>(`/work-orders/${w.id}/safety-items`, { items: [input] });
      if (r.held) notifyWarning(t('safety.gate.addedHeld'));
    } catch (e) { notifyError(e); }
    await reload();
  };
  // B2: a permit type or a point added to running work puts it on hold; say so before it happens.
  const add = (kind: 'hazard' | 'permitType' | 'isolationPoint') => (input: PlanItemInput) => {
    if (addWarns(w, kind)) confirmAction(t('safety.gate.addWarn'), () => doAdd(input)); else void doAdd(input);
  };
  const fromPlan = async () => {
    try {
      const r = await post<{ added: number; skippedIsolationPoints: number; held?: boolean }>(`/work-orders/${w.id}/safety/from-plan`);
      notifySuccess(t('safety.wo.fromPlanAdded', { count: r.added }));
      if (r.skippedIsolationPoints > 0) notifyWarning(t('safety.gate.skipped', { count: r.skippedIsolationPoints }));
      if (r.held) notifyWarning(t('safety.gate.addedHeld'));
    } catch (e) { notifyError(e); }
    await reload();
  };
  const fromPlanClick = () => (addWarns(w, 'permitType') ? confirmAction(t('safety.gate.addWarn'), fromPlan) : void fromPlan());
  const remove = (path: string, name: string) => confirmDelete(name, async () => { try { await del(path); } catch (e) { notifyError(e); } await reload(); });

  // Start reasons while the work can start, completion reasons while it runs; nothing on finished work.
  const blocked = whyBlocked(w.status, data.gate);
  return (
    <Stack gap="md" maw={1000}>
      {blocked && (
        <Alert color="orange" icon={<IconLock size={16} />} title={t(blocked.title)}>
          <Stack gap={4}>{blocked.lines.map((r) => <Text key={r} fz="sm">{r}</Text>)}</Stack>
        </Alert>
      )}

      <Card data-help="wo.safety.permits">
        <Title order={5} mb="xs">{t('safety.wo.permits')}</Title>
        {data.requirements.length === 0 && <Text fz="sm" c="dimmed">{t('safety.wo.noPermits')}</Text>}
        <Stack gap="sm">
          {data.requirements.map((r) => {
            const live = r.permits.some(isLivePermit);
            return (
              <Stack key={r.id} gap={6} p="xs" style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 6 }}>
                <Group justify="space-between" wrap="nowrap">
                  <Group gap="xs"><Text fw={600} fz="sm">{r.code} · {r.name}</Text>{r.source === 'Request' && <Badge size="xs" variant="light" color="gray">{t('safety.wo.byRequest')}</Badge>}</Group>
                  <Group gap={6} wrap="nowrap">
                    {canExec && open && !live && <Button size="compact-xs" variant="light" leftSection={<IconPlus size={14} />} onClick={() => setRequest({ typeId: r.permitTypeId, label: `${r.code} · ${r.name}` })}>{t('safety.wo.requestPermit')}</Button>}
                    {canManage && open && !live && <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => remove(`/work-orders/${w.id}/permit-requirements/${r.id}`, r.name ?? '')}><IconTrash size={16} /></ActionIcon>}
                  </Group>
                </Group>
                {r.permits.length === 0 && <Text fz="xs" c="dimmed">{t('safety.wo.noPermit')}</Text>}
                {r.permits.map((p) => {
                  const shown = permitShown(p, now);
                  return (
                    <Group key={p.id} gap="xs">
                      <Anchor component={Link} to={`/permits/${p.id}`} fz="sm" fw={500}>{p.number}</Anchor>
                      <StatusChip tone={permitTone(shown)} label={shown === 'Expired' ? t('safety.wo.expired') : t(`permitStatus.${shown}`)} />
                      {p.status === 'Issued' && p.validTo && <Text fz="xs" c="dimmed">{t('safety.wo.validUntil', { time: fmtDateTime(p.validTo) })}</Text>}
                      <Text fz="xs" c="dimmed">{p.holderName}</Text>
                    </Group>
                  );
                })}
              </Stack>
            );
          })}
        </Stack>
        {canExec && open && <Group mt="sm"><Button data-help="wo.safety.request-permit" size="xs" variant="default" leftSection={<IconPlus size={14} />} onClick={() => setRequest({})}>{t('safety.wo.requestPermit')}</Button></Group>}
      </Card>

      <Card data-help="wo.safety.points">
        <Group justify="space-between" mb="xs">
          <Title order={5}>{t('safety.wo.locks')}</Title>
          {canExec && needsSignOff(data.isolations) && <Button data-help="wo.safety.sign-off" size="compact-sm" onClick={() => setSigning(true)}>{t('safety.wo.signOff')}</Button>}
        </Group>
        {data.isolations.length === 0 && <Text fz="sm" c="dimmed">{t('safety.wo.noLocks')}</Text>}
        {data.isolations.length > 0 && (
          <Table.ScrollContainer minWidth={640}>
            <Table verticalSpacing={6}>
              <Table.Tbody>
                {data.isolations.map((i) => {
                  const state = lockState(i);
                  const next = nextLockAction(i);
                  const again = canLockAgain(i);
                  const doneBy = state === 'signedOff' ? [i.signedOffByName, i.signedOffAt] : state === 'removed' ? [i.removedByName, i.removedAt] : state === 'checked' ? [i.verifiedByName, i.verifiedAt] : state === 'on' ? [i.appliedByName, i.appliedAt] : [];
                  return (
                    <Table.Tr key={i.id}>
                      <Table.Td>
                        <Text fz="sm" fw={600}>{i.code}</Text>
                        <Text fz="sm">{i.where}</Text>
                        <Text fz="xs" c="dimmed">{[enumLabel('energy', i.energyType, t), enumLabel('lock', i.lockType, t), enumLabel('verify', i.verifyMethod, t)].join(' · ')}</Text>
                        {i.sharedWith.length > 0 && <Text fz="xs" c="orange">{t('safety.wo.alsoRelies', { numbers: i.sharedWith.join(', ') })}</Text>}
                      </Table.Td>
                      <Table.Td>
                        <StatusChip tone={lockTone(state)} label={t(`safety.wo.state.${state}`)} />
                        {i.lockNumber && state !== 'planned' && <Text fz="xs" c="dimmed">{t('safety.wo.lockNo', { number: i.lockNumber })}</Text>}
                        {doneBy[0] && <Text fz="xs" c="dimmed">{doneBy[0]} · {fmtDateTime(doneBy[1])}</Text>}
                      </Table.Td>
                      <Table.Td ta="end">
                        <Group gap={6} justify="flex-end" wrap="nowrap">
                          {canExec && next && (next === 'apply' ? lockable : true) && <Button size="compact-xs" onClick={() => setLock({ id: i.id, move: next })}>{t(`safety.wo.move.${next}`)}</Button>}
                          {canExec && next === 'verify' && canRemove(i) && <Button size="compact-xs" variant="default" color="orange" onClick={() => setLock({ id: i.id, move: 'remove' })}>{t('safety.wo.move.remove')}</Button>}
                          {canExec && again && lockable && <Button size="compact-xs" variant="default" onClick={() => setLock({ id: i.id, move: 'apply' })}>{t('safety.wo.lockAgain')}</Button>}
                          {canManage && open && !i.appliedAt && <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => remove(`/work-orders/${w.id}/isolations/${i.id}`, i.code)}><IconTrash size={16} /></ActionIcon>}
                        </Group>
                      </Table.Td>
                    </Table.Tr>
                  );
                })}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </Card>

      <Card>
        <Title order={5} mb="xs">{t('safety.wo.hazards')}</Title>
        {data.hazards.length === 0 && <Text fz="sm" c="dimmed">{t('safety.wo.noHazards')}</Text>}
        <Stack gap={6}>
          {data.hazards.map((h) => (
            <Group key={h.stepId} justify="space-between" wrap="nowrap" align="flex-start">
              <Stack gap={0} style={{ minWidth: 0 }}>
                <Group gap="xs"><IconShieldCheck size={16} color="var(--mantine-color-orange-6)" /><Text fz="sm" fw={600}>{h.code} · {h.name}</Text></Group>
                <Text fz="sm" c="dimmed" style={{ whiteSpace: 'pre-wrap' }}>{h.description}</Text>
              </Stack>
              <Group gap="xs" wrap="nowrap">
                <StatusChip tone={h.answered ? 'done' : 'caution'} label={t(h.answered ? 'safety.wo.answered' : 'safety.wo.toAnswer')} />
                <Anchor component="button" type="button" fz="xs" onClick={onShowSteps}>{t('safety.wo.showStep')}</Anchor>
              </Group>
            </Group>
          ))}
        </Stack>
      </Card>

      {canEdit && open && (
        <Card>
          <Group justify="space-between" mb="xs" wrap="wrap">
            <Title order={5}>{t('safety.wo.addItems')}</Title>
            <Group gap="xs">
              {data.planHasMore && <Button data-help="wo.safety.add-from-plan" size="xs" variant="light" onClick={fromPlanClick}>{t('safety.wo.addFromPlan')}</Button>}
              {aiOn(ai) && <Button size="xs" variant="light" color="violet" leftSection={<IconSparkles size={14} />} onClick={() => setSuggest(true)}>{t('safety.suggest.button')}</Button>}
            </Group>
          </Group>
          <Stack gap="sm">
            <HazardAdder held={held} onAdd={add('hazard')} />
            <TypeAdder held={held} onAdd={add('permitType')} />
            <PointAdder held={held} siteId={w.siteId} assetId={w.assetId} onAdd={add('isolationPoint')} />
          </Stack>
        </Card>
      )}

      {request && <RequestPermitDialog w={w} permitTypeId={request.typeId} permitTypeLabel={request.label} onClose={() => setRequest(null)} onDone={reload} />}
      {lock && lockRow && <LockDialog workOrderId={w.id} row={lockRow} move={lock.move} onClose={() => setLock(null)} onDone={reload} />}
      {signing && <SignOffDialog workOrderId={w.id} rows={data.isolations} onClose={() => setSigning(false)} onDone={reload} />}
      {suggest && <SuggestDialog subject={{ workOrderId: w.id }} itemsPath={`/work-orders/${w.id}/safety-items`} siteId={w.siteId} assetId={w.assetId ?? null}
        canMakePoints={canManage} confirmHold={w.status === 'InProgress'} onClose={() => setSuggest(false)} onAdded={reload} />}
    </Stack>
  );
}
