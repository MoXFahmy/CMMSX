import { useMemo, useState } from 'react';
import { Anchor, Badge, Button, Card, Checkbox, Group, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get, post } from '@/api/client';
import type { FmeaItemView, FmeaListResponse, FmeaProposalDetail, ManualAddRow, ManualTemplateDraft, PmTaskListItem } from '@/api/types';
import { pick } from '@/components/bilingual';
import { notifySuccess } from '@/components/utils';
import { nextManualCodes, pageLabel, pageLink, usablePage } from './fmea';

export const templateOf = (item: FmeaItemView) => item.payload as ManualTemplateDraft;

/** `code` is null until the person edits it: the shown code is then the next free one. */
type Row = { code: string | null; name: string; failureModeId: string | null; pageNumbers: boolean };

/** A page as the review shows it: "p. 7" with an "Open page" link in a new tab, or "page ?" with no link when the page is not known (never guessed). */
function Page({ page, pageCount, attachmentId }: { page: number | null | undefined; pageCount: number | null; attachmentId: string | null }) {
  const { t } = useTranslation();
  const known = usablePage(page, pageCount);
  return (
    <span style={{ display: 'inline-flex', gap: 6, whiteSpace: 'nowrap' }}>
      <Text component="span" fz="xs" c={known ? 'dimmed' : 'orange'} fw={known ? 400 : 600}>{pageLabel(known, t)}</Text>
      {known !== null && attachmentId && <Anchor fz="xs" href={pageLink(attachmentId, known)} target="_blank" rel="noopener noreferrer">{t('fmea.manualReview.openPage')}</Anchor>}
    </span>
  );
}

/**
 * The AI's reading of a manual (0.39.0): each proposed work template with its interval, the page it was found on and its steps, each step with its
 * page. A page outside the manual is shown as "page ?". Per ticked template the person sets the code and name, may link a failure mode of the
 * category and choose to add page numbers to the steps. "Add ticked" needs PM rights too; "Dismiss the rest" dismisses the open rows left unticked.
 */
export function ManualReview({ detail, canAdd, canDismiss, act, onClose }: {
  detail: FmeaProposalDetail; canAdd: boolean; canDismiss: boolean; act: (run: () => Promise<unknown>) => Promise<boolean>; onClose: () => void;
}) {
  const { t } = useTranslation();
  const items = detail.items.filter((i) => i.kind === 'Template');
  const { data: modes } = useQuery({ queryKey: ['fmea-modes', detail.assetCategoryId, null, false], queryFn: () => get<FmeaListResponse>('/failure-modes', { categoryId: detail.assetCategoryId, band: null, inactive: false }), enabled: !!detail.assetCategoryId });
  const { data: templates } = useQuery({ queryKey: ['pm-tasks'], queryFn: () => get<PmTaskListItem[]>('/pm-tasks') });
  // Without PM rights nothing can be added, so nothing starts ticked: the ticks choose what to dismiss.
  const [ticked, setTicked] = useState<Set<string>>(() => new Set(canAdd ? items.filter((i) => i.state === 'Open').map((i) => i.id) : []));
  const [rows, setRows] = useState<Record<string, Row>>(() => Object.fromEntries(items.map((i) => [i.id, { code: null, name: templateOf(i).name, failureModeId: null, pageNumbers: true }])));
  const defaults = useMemo(() => nextManualCodes(detail.categoryCode, (templates ?? []).map((x) => x.code), items.length), [detail.categoryCode, templates, items.length]);
  const codeOf = (id: string) => rows[id].code ?? defaults[items.findIndex((x) => x.id === id)];
  const [busy, setBusy] = useState(false);
  const live = detail.status === 'Ready';
  const open = items.filter((i) => i.state === 'Open');
  const chosen = open.filter((i) => ticked.has(i.id));
  const rest = open.filter((i) => !ticked.has(i.id));
  const flip = (id: string, on: boolean) => setTicked((cur) => { const next = new Set(cur); if (on) next.add(id); else next.delete(id); return next; });
  const edit = (id: string, patch: Partial<Row>) => setRows((cur) => ({ ...cur, [id]: { ...cur[id], ...patch } }));
  const attachmentId = detail.fileName ? detail.attachmentId : null;

  const add = async () => {
    setBusy(true);
    const body: { rows: ManualAddRow[] } = { rows: chosen.map((i) => ({ itemId: i.id, code: codeOf(i.id).trim(), name: rows[i.id].name.trim(), failureModeId: rows[i.id].failureModeId, pageNumbers: rows[i.id].pageNumbers })) };
    const ok = await act(async () => {
      const r = await post<{ created: string[] }>(`/failure-modes/proposals/${detail.id}/add-templates`, body);
      notifySuccess(t('fmea.manualReview.added', { count: r.created.length }));
    });
    setBusy(false);
    if (ok && rest.length === 0) onClose();
  };
  // With PM rights the button dismisses the rest (what is left unticked); without them it dismisses what is ticked.
  const toDismiss = canAdd ? rest : chosen;
  const dismiss = async () => {
    setBusy(true);
    const ok = await act(async () => { await post(`/failure-modes/proposals/${detail.id}/dismiss`, { itemIds: toDismiss.map((i) => i.id) }); notifySuccess(t('fmea.manualReview.dismissed', { count: toDismiss.length })); });
    setBusy(false);
    if (ok && toDismiss.length === open.length) onClose();
  };

  return (
    <Stack gap="md">
      <Text fz="sm" c="dimmed">{t('fmea.manualReview.hint')}</Text>
      {items.map((i) => {
        const d = templateOf(i);
        const r = rows[i.id];
        const on = i.state === 'Open';
        return (
          <Card key={i.id} withBorder padding="sm" opacity={on ? 1 : 0.6}>
            <Stack gap={6}>
              <Group justify="space-between" align="flex-start" wrap="nowrap">
                <Checkbox label={<Text fw={600} component="span">{d.name}</Text>} checked={on && ticked.has(i.id)} disabled={!on || !live || !(canAdd || canDismiss)} onChange={(e) => flip(i.id, e.currentTarget.checked)} />
                <Group gap="xs" wrap="nowrap">
                  {i.state === 'Added' && <Badge color="green" variant="light">{t('fmea.draftReview.stateAdded')}</Badge>}
                  {i.state === 'Dismissed' && <Badge color="gray" variant="light">{t('fmea.draftReview.stateDismissed')}</Badge>}
                </Group>
              </Group>
              <Group gap="md" wrap="wrap">
                {d.frequency && d.unit && <Text fz="sm">{t('fmea.manualReview.interval', { n: d.frequency, unit: t(`pm.units.${d.unit}`) })}</Text>}
                {d.trade && <Text fz="sm">{t('fmea.trade')}: {d.trade}</Text>}
                {d.estimatedHours != null && <Text fz="sm">{t('fmea.hours')}: {d.estimatedHours}</Text>}
                <Group gap={4} wrap="nowrap"><Text fz="sm">{t('fmea.manualReview.foundOn')}</Text><Page page={d.page} pageCount={detail.pageCount} attachmentId={attachmentId} /></Group>
              </Group>
              {d.quote && <Text fz="sm" c="dimmed" fs="italic">“{d.quote}”</Text>}
              {d.steps.length > 0 && (
                <Stack gap={2}>
                  <Text fz="sm" fw={700}>{t('fmea.steps')} ({d.steps.length})</Text>
                  {d.steps.map((s, n) => (
                    <Group key={n} gap={8} wrap="nowrap" align="flex-start">
                      <Text fz="sm" style={{ flex: 1 }}>{n + 1}. {s.text}{s.unit ? ` (${s.unit})` : ''}</Text>
                      <Page page={s.page} pageCount={detail.pageCount} attachmentId={attachmentId} />
                    </Group>
                  ))}
                </Stack>
              )}
              {on && live && canAdd && (
                <SimpleGrid cols={{ base: 1, sm: 2 }} mt={4}>
                  <TextInput label={t('common.code')} maxLength={50} value={codeOf(i.id)} onChange={(e) => edit(i.id, { code: e.currentTarget.value })} />
                  <TextInput label={t('fmea.adopt.templateName')} maxLength={300} value={r.name} onChange={(e) => edit(i.id, { name: e.currentTarget.value })} />
                  <Select label={t('fmea.manualReview.linkMode')} placeholder={t('fmea.manualReview.noMode')} clearable searchable value={r.failureModeId} onChange={(v) => edit(i.id, { failureModeId: v })}
                    data={(modes?.rows ?? []).map((m) => ({ value: m.id, label: pick(m.name, m.nameAr) }))} nothingFoundMessage={t('common.noRecords')} />
                  <Checkbox mt={{ base: 0, sm: 28 }} label={t('fmea.manualReview.pageNumbers')} checked={r.pageNumbers} onChange={(e) => edit(i.id, { pageNumbers: e.currentTarget.checked })} />
                </SimpleGrid>
              )}
            </Stack>
          </Card>
        );
      })}
      <Group justify="space-between">
        <Text fz="sm" c="dimmed">{t('fmea.draftReview.ticked', { count: chosen.length })}</Text>
        <Group gap="sm">
          <Button variant="default" onClick={onClose}>{t('common.close')}</Button>
          {canDismiss && <Button variant="light" color="gray" loading={busy} disabled={!live || toDismiss.length === 0} onClick={() => void dismiss()}>{t(canAdd ? 'fmea.draftReview.dismissRest' : 'fmea.manualReview.dismissTicked')}</Button>}
          {canAdd && <Button data-help="fmea.manual.add" loading={busy} disabled={!live || chosen.length === 0 || chosen.some((i) => !codeOf(i.id).trim() || !rows[i.id].name.trim())} onClick={() => void add()}>{t('fmea.draftReview.addTicked')}</Button>}
        </Group>
      </Group>
    </Stack>
  );
}
