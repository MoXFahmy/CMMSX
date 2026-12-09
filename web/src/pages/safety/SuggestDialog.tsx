import { useMemo, useRef, useState } from 'react';
import { Alert, Badge, Button, Checkbox, Group, Loader, Modal, Stack, Text } from '@mantine/core';
import { IconSparkles } from '@tabler/icons-react';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { SafetySuggestion } from '@/api/types';
import { confirmAction } from '@/components/confirm';
import { notifyError, notifySuccess, notifyWarning } from '@/components/utils';
import { addSuggested, enumLabel, startUnticked } from './safety';

/** What the AI is asked about: exactly one of an asset, a work template or a work order. */
export type SuggestSubject = { assetId?: string; pmTaskId?: string; workOrderId?: string };

/** The id a row has while it is on the screen: its kind and where it is in the answer. */
const rowId = (kind: 'hazard' | 'type' | 'point' | 'new', key: string | number) => `${kind}:${key}`;

/** Every row the answer holds, in the order they are shown. */
export function suggestionRows(s: SafetySuggestion): { id: string; kind: 'hazard' | 'type' | 'point' | 'new'; label: string; detail?: string; reason: string }[] {
  return [
    ...s.hazards.map((h) => ({ id: rowId('hazard', h.id), kind: 'hazard' as const, label: `${h.code} · ${h.name}`, reason: h.reason })),
    ...s.permitTypes.map((p) => ({ id: rowId('type', p.id), kind: 'type' as const, label: `${p.code} · ${p.name}`, reason: p.reason })),
    ...s.points.map((p) => ({ id: rowId('point', p.id), kind: 'point' as const, label: `${p.code} · ${p.where}`, reason: p.reason })),
    ...s.newPoints.map((p, i) => ({ id: rowId('new', i), kind: 'new' as const, label: p.where, reason: p.reason })),
  ];
}

/** The answer as a person sees it: new isolation points only for someone who may make them (permits.manage); anyone else would be refused. */
export const visibleSuggestion = (s: SafetySuggestion, canMakePoints: boolean): SafetySuggestion => (canMakePoints ? s : { ...s, newPoints: [] });

/** The rows of an answer with a box each, all unticked: the AI only suggests, a person ticks. */
export function SuggestChoices({ suggestion, ticked, onToggle }: { suggestion: SafetySuggestion; ticked: ReadonlySet<string>; onToggle: (id: string, on: boolean) => void }) {
  const { t } = useTranslation();
  const rows = suggestionRows(suggestion);
  const sections: { kind: 'hazard' | 'type' | 'point' | 'new'; title: string }[] = [
    { kind: 'hazard', title: t('safety.plan.hazards') }, { kind: 'type', title: t('safety.plan.permitTypes') },
    { kind: 'point', title: t('safety.plan.points') }, { kind: 'new', title: t('safety.suggest.newPoints') },
  ];
  if (rows.length === 0) return <Text c="dimmed">{t('safety.suggest.nothing')}</Text>;
  return (
    <Stack gap="md" data-help="asset.safety.suggestions">
      {sections.map((s) => {
        const own = rows.filter((r) => r.kind === s.kind);
        if (own.length === 0) return null;
        return (
          <Stack key={s.kind} gap={6}>
            <Text fw={600} fz="sm">{s.title}</Text>
            {own.map((r) => {
              const point = s.kind === 'new' ? suggestion.newPoints[Number(r.id.split(':')[1])] : null;
              return (
                <Checkbox key={r.id} checked={ticked.has(r.id)} onChange={(e) => onToggle(r.id, e.currentTarget.checked)}
                  label={<Group gap={6}><Text fz="sm" fw={500}>{r.label}</Text>{point && <Badge variant="light" size="xs">{t('safety.suggest.new')}</Badge>}</Group>}
                  description={<>{point && <Text fz="xs" component="span" display="block">{[enumLabel('energy', point.energyType, t), enumLabel('lock', point.lockType, t), enumLabel('verify', point.verifyMethod, t)].join(' · ')}</Text>}{r.reason}</>} />
              );
            })}
          </Stack>
        );
      })}
    </Stack>
  );
}

/**
 * "Suggest with AI" (0.40.0): asks the assistant for hazards, permit types and isolation points for an asset, a work template or a work order, and shows
 * them unticked with the reason for each. Nothing is saved until "Add ticked" (see <c>addSuggested</c>). A refused add shows the server's sentence and
 * reloads the plan; pressing it again makes no point twice. New points are shown only when <c>canMakePoints</c> (permits.manage). On running work
 * (<c>confirmHold</c>) a ticked permit type or point puts the work on hold (B2): the person is warned first and told after.
 */
export function SuggestDialog({ subject, itemsPath, siteId, assetId, canMakePoints = true, confirmHold = false, onClose, onAdded }: {
  subject: SuggestSubject; itemsPath: string; siteId?: string | null; assetId?: string | null; canMakePoints?: boolean; confirmHold?: boolean; onClose: () => void; onAdded: () => unknown;
}) {
  const { t } = useTranslation();
  // One paid answer per opening: no refetch on focus or remount.
  const { data: answer, error, isFetching, refetch } = useQuery({
    queryKey: ['safety-suggest', subject], queryFn: () => post<SafetySuggestion>('/safety/suggest', subject),
    staleTime: Infinity, gcTime: 0, retry: false, refetchOnWindowFocus: false, refetchOnReconnect: false,
  });
  const data = useMemo(() => (answer ? visibleSuggestion(answer, canMakePoints) : undefined), [answer, canMakePoints]);
  const [ticked, setTicked] = useState<Set<string>>(() => startUnticked([]));
  const [busy, setBusy] = useState(false);
  // The points this opening already made, by their row in the answer: pressing "Add ticked" again uses them instead of making them twice.
  const made = useRef(new Map<number, string>());
  const rows = useMemo(() => (data ? suggestionRows(data) : []), [data]);
  const chosen = rows.filter((r) => ticked.has(r.id));
  const toggle = (id: string, on: boolean) => setTicked((cur) => { const next = new Set(cur); if (on) next.add(id); else next.delete(id); return next; });

  const add = async () => {
    if (!data) return;
    setBusy(true);
    try {
      const r = await addSuggested({ get, post }, data, chosen.map((c) => c.id), { itemsPath, siteId, assetId }, made.current, t('safety.suggest.needsSite'));
      notifySuccess(t('safety.suggest.added', { count: r.added }));
      if (r.held) notifyWarning(t('safety.gate.addedHeld'));
      await onAdded();
      onClose();
    } catch (e) { notifyError(e); await onAdded(); } finally { setBusy(false); }
  };
  // B2: a permit type or an isolation point added to running work holds it; say so before it happens (hazards never hold).
  const holds = confirmHold && chosen.some((c) => c.kind !== 'hazard');
  const addClick = () => (holds ? confirmAction(t('safety.gate.addWarn'), add) : void add());

  return (
    <Modal opened onClose={onClose} title={<Group gap={6}><IconSparkles size={18} />{t('safety.suggest.title')}</Group>} size="lg">
      <Stack>
        <Text fz="sm" c="dimmed">{t('safety.suggest.hint')}</Text>
        {isFetching && !data && <Group gap="xs"><Loader size="sm" /><Text fz="sm">{t('safety.suggest.working')}</Text></Group>}
        {error && !data && (
          <Alert color="red" variant="light" title={t('safety.suggest.failed')}>
            <Stack gap="xs"><Text fz="sm">{error.message}</Text><div><Button size="xs" variant="default" loading={isFetching} onClick={() => void refetch()}>{t('safety.suggest.tryAgain')}</Button></div></Stack>
          </Alert>
        )}
        {data && <SuggestChoices suggestion={data} ticked={ticked} onToggle={toggle} />}
        {data && !canMakePoints && <Text fz="xs" c="dimmed">{t('safety.suggest.newPointsManagers')}</Text>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button loading={busy} disabled={chosen.length === 0} onClick={addClick}>{t('safety.suggest.addTicked')}</Button>
        </Group>
      </Stack>
    </Modal>
  );
}
