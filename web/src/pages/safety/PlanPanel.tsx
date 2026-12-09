import { useState } from 'react';
import { ActionIcon, Badge, Button, Card, Group, Select, Stack, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconSparkles, IconTrash } from '@tabler/icons-react';
import { del, get, post } from '@/api/client';
import type { Hazard, IsolationPointRow, PermitTypeRow, PlanItem, PlanItemInput } from '@/api/types';
import { aiOn, useAiStatus } from '@/components/aiStatus';
import { pick } from '@/components/bilingual';
import { notifyError } from '@/components/utils';
import { IsolationPointEditor } from './IsolationPointsTab';
import { SuggestDialog } from './SuggestDialog';
import { addedByLine, planItemLabel, planOf } from './safety';

type Owner = 'asset' | 'template';

/** The plan's routes: an asset's, or a work template's (which holds no isolation points). */
const base = (owner: Owner, id: string) => (owner === 'asset' ? `/assets/${id}` : `/pm-tasks/${id}`);

/**
 * A safety plan (0.40.0), on an asset's Safety tab or a work template's page: its hazards, permit types and (asset only) isolation points. With
 * <c>canEdit</c> (permits.manage) items are added from the active lists, new isolation points are made on the asset's site, and AI suggestions are
 * ticked in. A point left on another site (after a transfer) is marked; a point's live permits are named. Work orders made from it copy the active items.
 */
export function PlanPanel({ owner, id, siteId, assetLabel, canEdit }: { owner: Owner; id: string; siteId?: string; assetLabel?: string; canEdit: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { data: ai } = useAiStatus();
  const key = ['safety-plan', owner, id];
  const { data } = useQuery({ queryKey: key, queryFn: () => get<{ items: PlanItem[] }>(`${base(owner, id)}/safety`) });
  const items = data?.items ?? [];
  const [suggest, setSuggest] = useState(false);
  const [creating, setCreating] = useState(false);
  const reload = () => qc.invalidateQueries({ queryKey: key });
  const add = async (input: PlanItemInput) => {
    try { await post(`${base(owner, id)}/safety-items`, { items: [input] }); await reload(); } catch (e) { notifyError(e); await reload(); }
  };
  const remove = async (item: PlanItem) => {
    try { await del(`${base(owner, id)}/safety-items/${item.id}`); await reload(); } catch (e) { notifyError(e); await reload(); }
  };
  const subject = owner === 'asset' ? { assetId: id } : { pmTaskId: id };

  return (
    <Card>
      <Group justify="space-between" mb="xs" wrap="wrap">
        <div><Title order={5}>{t('safety.plan.title')}</Title><Text fz="sm" c="dimmed">{t(owner === 'asset' ? 'safety.plan.assetHint' : 'safety.plan.templateHint')}</Text></div>
        {canEdit && aiOn(ai) && <Button size="xs" variant="light" color="violet" leftSection={<IconSparkles size={14} />} data-help="asset.safety.suggest" onClick={() => setSuggest(true)}>{t('safety.suggest.button')}</Button>}
      </Group>
      <Stack gap="md">
        <PlanSection title={t('safety.plan.hazards')} empty={t('safety.plan.noHazards')} items={planOf(items, 'hazard')} canEdit={canEdit} onRemove={remove}
          adder={canEdit && <HazardAdder held={items} onAdd={add} />} />
        <PlanSection title={t('safety.plan.permitTypes')} empty={t('safety.plan.noPermitTypes')} items={planOf(items, 'permitType')} canEdit={canEdit} onRemove={remove}
          adder={canEdit && <TypeAdder held={items} onAdd={add} />} />
        {owner === 'asset' && siteId && (
          <PlanSection helpProps={{ 'data-help': 'asset.safety.points' }} title={t('safety.plan.points')} empty={t('safety.plan.noPoints')} items={planOf(items, 'isolationPoint')} canEdit={canEdit} onRemove={remove}
            adder={canEdit && <PointAdder held={items} siteId={siteId} assetId={id} onAdd={add} onNew={() => setCreating(true)} />} />
        )}
      </Stack>
      {suggest && <SuggestDialog subject={subject} itemsPath={`${base(owner, id)}/safety-items`} siteId={siteId} assetId={owner === 'asset' ? id : null} onClose={() => setSuggest(false)} onAdded={reload} />}
      {creating && siteId && <IsolationPointEditor editing={null} defaults={{ siteId, assetId: id }} assetLabel={assetLabel} onClose={() => setCreating(false)}
        onSaved={(p) => void add({ isolationPointId: p.id, fromAi: false })} />}
    </Card>
  );
}

/** One kind of item in the plan: each with its words, who added it and, for a point, "On another site" and "Used by live permits". */
function PlanSection({ title, empty, items, canEdit, onRemove, adder, helpProps }: {
  title: string; empty: string; items: PlanItem[]; canEdit: boolean; onRemove: (i: PlanItem) => void; adder: React.ReactNode; helpProps?: { 'data-help'?: string };
}) {
  const { t } = useTranslation();
  return (
    <Stack gap={6} {...helpProps}>
      <Text fw={600} fz="sm">{title}</Text>
      {items.length === 0 && <Text fz="sm" c="dimmed">{empty}</Text>}
      {items.map((i) => {
        const line = addedByLine(i, t);
        return (
          <Group key={i.id} justify="space-between" wrap="nowrap" align="flex-start" p={6} style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 6 }}>
            <Stack gap={2} style={{ minWidth: 0 }}>
              <Group gap={6}>
                <Text fz="sm" fw={500}>{planItemLabel(i)}</Text>
                {!i.isActive && <Badge variant="light" color="gray" size="sm">{t('common.inactive')}</Badge>}
                {i.onAnotherSite && <Badge variant="light" color="orange" size="sm">{t('safety.plan.anotherSite')}</Badge>}
              </Group>
              {line && <Text fz="xs" c="dimmed">{line}</Text>}
              {i.usedBy.length > 0 && <Text fz="xs" c="orange">{t('safety.plan.usedBy', { numbers: i.usedBy.join(', ') })}</Text>}
            </Stack>
            {canEdit && <ActionIcon variant="subtle" color="red" aria-label={t('common.delete')} onClick={() => onRemove(i)}><IconTrash size={16} /></ActionIcon>}
          </Group>
        );
      })}
      {adder}
    </Stack>
  );
}

/** A picker of what the plan doesn't hold yet, with its Add button. */
function Adder({ label, options, onPick, extra }: { label: string; options: { value: string; label: string }[]; onPick: (id: string) => void; extra?: React.ReactNode }) {
  const { t } = useTranslation();
  const [value, setValue] = useState<string | null>(null);
  return (
    <Group gap="xs" align="flex-end" wrap="wrap">
      <Select size="xs" style={{ flex: '1 1 220px' }} aria-label={label} placeholder={label} searchable clearable data={options} value={value} onChange={setValue} nothingFoundMessage={t('common.noRecords')} />
      <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} disabled={!value} onClick={() => { if (value) { onPick(value); setValue(null); } }}>{t('common.add')}</Button>
      {extra}
    </Group>
  );
}

/** What a plan already holds, by the id of each item: a work order's own plan is read the same way. */
export type Held = Pick<PlanItem, 'hazardId' | 'permitTypeId' | 'isolationPointId'>;

export function HazardAdder({ held, onAdd }: { held: Held[]; onAdd: (i: PlanItemInput) => void }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['hazards', 'active'], queryFn: () => get<Hazard[]>('/hazards', { active: true }) });
  const have = new Set(held.map((i) => i.hazardId));
  return <Adder label={t('safety.plan.addHazard')} options={(data ?? []).filter((h) => !have.has(h.id)).map((h) => ({ value: h.id, label: `${h.code} · ${pick(h.name, h.nameAr)}` }))}
    onPick={(id) => onAdd({ hazardId: id, fromAi: false })} />;
}

export function TypeAdder({ held, onAdd }: { held: Held[]; onAdd: (i: PlanItemInput) => void }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['permit-types', 'active'], queryFn: () => get<PermitTypeRow[]>('/permit-types', { active: true }) });
  const have = new Set(held.map((i) => i.permitTypeId));
  return <Adder label={t('safety.plan.addPermitType')} options={(data ?? []).filter((p) => !have.has(p.id)).map((p) => ({ value: p.id, label: `${p.code} · ${pick(p.name, p.nameAr)}` }))}
    onPick={(id) => onAdd({ permitTypeId: id, fromAi: false })} />;
}

/** Points of the asset's own site that are active and not in the plan; "New isolation point" (where the plan can make one) makes one for this asset. */
export function PointAdder({ held, siteId, assetId, onAdd, onNew }: { held: Held[]; siteId: string; assetId?: string | null; onAdd: (i: PlanItemInput) => void; onNew?: () => void }) {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ['isolation-points', 'active', siteId], queryFn: () => get<IsolationPointRow[]>('/isolation-points', { siteId, active: true }) });
  const have = new Set(held.map((i) => i.isolationPointId));
  // The asset's own points first.
  const points = (data ?? []).filter((p) => !have.has(p.id)).sort((a, b) => Number(!!assetId && b.assetId === assetId) - Number(!!assetId && a.assetId === assetId));
  return <Adder label={t('safety.plan.addPoint')} options={points.map((p) => ({ value: p.id, label: `${p.code} · ${pick(p.where, p.whereAr)}` }))}
    onPick={(id) => onAdd({ isolationPointId: id, fromAi: false })}
    extra={onNew && <Button data-help="asset.safety.new-point" size="xs" variant="default" leftSection={<IconPlus size={14} />} onClick={onNew}>{t('safety.plan.newPoint')}</Button>} />;
}
