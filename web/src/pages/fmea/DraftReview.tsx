import { useMemo, useState } from 'react';
import { Badge, Button, Card, Checkbox, Group, Stack, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import type { FmeaItemView, FmeaModeDraft, FmeaProposalDetail } from '@/api/types';
import { useCodeList } from '@/components/CodeSelect';
import { pick } from '@/components/bilingual';
import { notifySuccess } from '@/components/utils';
import { bandNameOf } from './fmea';
import { helpFirst } from '@/help/shell/anchor';
import { RpnChip } from './ModesTable';

/** An item's draft, as the server stored it. */
export const modeOf = (item: FmeaItemView) => item.payload as FmeaModeDraft;

/** The rows ticked at the start: every open row except one whose failure mode the FMEA already has. */
export const startTicked = (items: FmeaItemView[]): Set<string> => new Set(items.filter((i) => i.state === 'Open' && !modeOf(i).alreadyInFmea).map((i) => i.id));

/**
 * The AI's draft of a category's failure modes (0.39.0): each mode with its ratings, the reason for them, the cause codes it links and its tasks. Ticked
 * except a mode the FMEA already has. "Add ticked" makes failure modes of the ticked rows; "Dismiss the rest" dismisses the open rows left unticked.
 * Nothing is added until a person presses it.
 */
export function DraftReview({ detail, canManage, act, onClose }: {
  detail: FmeaProposalDetail; canManage: boolean; act: (run: () => Promise<unknown>) => Promise<boolean>; onClose: () => void;
}) {
  const { t } = useTranslation();
  const { data: codes } = useCodeList('/failure-codes');
  const names = useMemo(() => Object.fromEntries((codes ?? []).map((c) => [c.id, `${c.code} · ${pick(c.name, c.nameAr)}`])), [codes]);
  const items = detail.items.filter((i) => i.kind === 'Mode');
  const [ticked, setTicked] = useState<Set<string>>(() => startTicked(items));
  const [busy, setBusy] = useState(false);
  const live = detail.status === 'Ready';
  const open = items.filter((i) => i.state === 'Open');
  const chosen = open.filter((i) => ticked.has(i.id));
  const rest = open.filter((i) => !ticked.has(i.id));
  const flip = (id: string, on: boolean) => setTicked((cur) => { const next = new Set(cur); if (on) next.add(id); else next.delete(id); return next; });

  const add = async () => {
    setBusy(true);
    const ok = await act(async () => {
      const r = await post<{ created: string[] }>(`/failure-modes/proposals/${detail.id}/add-modes`, { itemIds: chosen.map((i) => i.id) });
      notifySuccess(t('fmea.draftReview.added', { count: r.created.length }));
    });
    setBusy(false);
    if (ok && rest.length === 0) onClose();
  };
  const dismiss = async () => {
    setBusy(true);
    const ok = await act(async () => { await post(`/failure-modes/proposals/${detail.id}/dismiss`, { itemIds: rest.map((i) => i.id) }); notifySuccess(t('fmea.draftReview.dismissed', { count: rest.length })); });
    setBusy(false);
    if (ok && chosen.length === 0) onClose();
  };

  return (
    <Stack gap="md">
      <Text fz="sm" c="dimmed">{t('fmea.draftReview.hint')}</Text>
      {items.map((i, ii) => {
        const m = modeOf(i);
        const rpn = m.severity * m.occurrence * m.detection;
        return (
          <Card key={i.id} {...helpFirst(ii, 'fmea.draft.first')} withBorder padding="sm" opacity={i.state === 'Open' ? 1 : 0.6}>
            <Stack gap={6}>
              <Group justify="space-between" align="flex-start" wrap="nowrap">
                <Checkbox fw={600} label={m.name} checked={i.state === 'Open' && ticked.has(i.id)} disabled={i.state !== 'Open' || !live || !canManage}
                  onChange={(e) => flip(i.id, e.currentTarget.checked)} styles={{ label: { fontWeight: 600 } }} />
                <Group gap="xs" wrap="nowrap">
                  {m.alreadyInFmea && <Badge color="gray" variant="light">{t('fmea.draftReview.already')}</Badge>}
                  {i.state === 'Added' && <Badge color="green" variant="light">{t('fmea.draftReview.stateAdded')}</Badge>}
                  {i.state === 'Dismissed' && <Badge color="gray" variant="light">{t('fmea.draftReview.stateDismissed')}</Badge>}
                  <RpnChip rpn={rpn} band={bandNameOf(rpn)} />
                </Group>
              </Group>
              <Text fz="sm">{t('fmea.draftReview.ratings', { s: m.severity, o: m.occurrence, d: m.detection })}</Text>
              {m.ratingReason && <Text fz="sm" c="dimmed">{t('fmea.draftReview.reason')}: {m.ratingReason}</Text>}
              {m.effect && <Text fz="sm"><b>{t('fmea.effect')}:</b> {m.effect}</Text>}
              {m.causes && <Text fz="sm"><b>{t('fmea.causes')}:</b> {m.causes}</Text>}
              {m.controls && <Text fz="sm"><b>{t('fmea.controls')}:</b> {m.controls}</Text>}
              {m.failureCodeIds.length > 0 && (
                <Group gap={6} wrap="wrap"><Text fz="sm" fw={700}>{t('fmea.codes')}:</Text>{m.failureCodeIds.map((id) => <Badge key={id} variant="outline" color="gray" tt="none">{names[id] ?? id}</Badge>)}</Group>
              )}
              {m.tasks.length > 0 && (
                <Stack gap={2}>
                  <Text fz="sm" fw={700}>{t('fmea.tasks')} ({m.tasks.length})</Text>
                  {m.tasks.map((k, n) => (
                    <Text key={n} fz="sm">• {k.description} <Text component="span" c="dimmed" fz="xs">
                      {t(`fmea.strategies.${k.strategy}`)}{k.frequency && k.unit ? ` · ${t('fmea.draftReview.every', { n: k.frequency, unit: t(`pm.units.${k.unit}`) })}` : ''}{k.steps.length > 0 ? ` · ${t('fmea.draftReview.steps', { count: k.steps.length })}` : ''}
                    </Text></Text>
                  ))}
                </Stack>
              )}
            </Stack>
          </Card>
        );
      })}
      <Group justify="space-between">
        <Text fz="sm" c="dimmed">{t('fmea.draftReview.ticked', { count: chosen.length })}</Text>
        <Group gap="sm">
          <Button variant="default" onClick={onClose}>{t('common.close')}</Button>
          {canManage && <Button variant="light" color="gray" loading={busy} disabled={!live || rest.length === 0} onClick={() => void dismiss()}>{t('fmea.draftReview.dismissRest')}</Button>}
          {canManage && <Button data-help="fmea.draft.add-ticked" loading={busy} disabled={!live || chosen.length === 0} onClick={() => void add()}>{t('fmea.draftReview.addTicked')}</Button>}
        </Group>
      </Group>
    </Stack>
  );
}
