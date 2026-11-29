import { ActionIcon, Alert, Anchor, Box, Button, Center, Group, Loader, Stack, Text, Tooltip } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconCheck, IconExternalLink, IconPlayerPlay, IconUserPlus, IconX } from '@tabler/icons-react';
import { get } from '@/api/client';
import type { WorkOrderDetail } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { CodeText } from '@/components/CodeText';
import { SlaText } from '@/components/SlaBadge';
import { StatusBadge } from '@/components/Badges';
import { PriorityBadge, WoStatusBadge } from '@/components/WorkBadges';
import { StoppedBadge } from '@/components/AccessWindowsEditor';
import { pick } from '@/components/bilingual';
import { downFor } from '@/components/downtime';
import { fmtDateTime, fmtQty } from '@/components/utils';
import { nextAction, type NextAction } from './sidePanel';

/** The panel's width on wide screens (px). */
export const SIDE_PANEL_WIDTH = 400;

function Section({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <Stack gap={2}>
      <Text fz={11.5} fw={600} tt="uppercase" style={{ letterSpacing: '0.08em', color: 'var(--cmx-label)' }}>{label}</Text>
      {children}
    </Stack>
  );
}

const actionIcon: Record<Exclude<NextAction, 'open'>, typeof IconCheck> = { assign: IconUserPlus, start: IconPlayerPlay, complete: IconCheck };

/**
 * The selected work order beside the list (wide screens, ruling P5/P7): read from the same `GET /work-orders/{id}` as the full
 * page (same query key, so the cache is shared). Its buttons only open the full page; nothing is changed from here.
 */
export function WorkOrderSidePanel({ id, onClose }: { id: string | null; onClose: () => void }) {
  const { t } = useTranslation();
  const { can, terms } = useAuth();
  const navigate = useNavigate();
  const { data: w, isLoading, error } = useQuery({ queryKey: ['work-order', id], queryFn: () => get<WorkOrderDetail>(`/work-orders/${id}`), enabled: !!id });
  if (!id) return null;

  const fullPage = `/work-orders/${id}`;
  const action = w ? nextAction({ status: w.status, assignees: w.assignees.map((a) => a.fullName) }, can) : 'open';
  const actionLabel = action === 'assign' ? t('wo.assignTechnician') : action === 'start' ? t(w?.status === 'OnHold' ? 'transition.resume' : 'transition.InProgress')
    : action === 'complete' ? t('transition.Completed') : '';
  const NextIcon = action !== 'open' ? actionIcon[action] : null;
  const place = w ? [w.site?.name, ...w.locationTrail.map((l) => l.name)].filter(Boolean).join(' › ') : '';

  return (
    <Box component="aside" aria-label={w ? `${w.number} · ${t('wo.details')}` : t('wo.details')} className="cmx-side-panel"
      w={SIDE_PANEL_WIDTH} p="md"
      style={{ flexShrink: 0, background: 'var(--cmx-panel)', borderInlineStart: '1px solid var(--cmx-line)', borderRadius: 6 }}>
      <Group justify="space-between" wrap="nowrap" gap="xs" mb="xs">
        {w ? <Anchor component={Link} to={fullPage} fw={600} fz="sm"><CodeText>{w.number}</CodeText></Anchor> : <span />}
        <Tooltip label={t('common.close')}><ActionIcon variant="subtle" color="gray" onClick={onClose} aria-label={t('common.close')}><IconX size={16} /></ActionIcon></Tooltip>
      </Group>
      {isLoading && <Center h={200}><Loader size="sm" /></Center>}
      {error && <Alert color="red">{(error as Error).message}</Alert>}
      {w && (
        <Stack gap="md">
          <Stack gap={6}>
            <Text fw={600} fz="lg" lh={1.3} lineClamp={3}>{pick(w.title, w.titleAr)}</Text>
            <Group gap={6}>
              <WoStatusBadge status={w.status} /><PriorityBadge value={w.priority} /><StoppedBadge show={!!w.onlyWhenStopped} size="xs" />
            </Group>
            <Text fz="xs" c="dimmed" lineClamp={1}>
              {t(`workType.${w.type}`)}{w.tradeName && ` · ${w.tradeName}`}{w.status === 'OnHold' && w.holdReason && ` · ${t(`holdReason.${w.holdReason}`)}`}
            </Text>
            <Group gap={6} wrap="nowrap"><Text fz="sm" c="dimmed">{t('wo.due')}</Text><SlaText deadline={w.dueAt ?? w.dueDate} state={w.sla.completion} /></Group>
          </Stack>

          <Group gap="xs">
            {NextIcon && <Button size="sm" leftSection={<NextIcon size={16} />} onClick={() => navigate(fullPage)}>{actionLabel}</Button>}
            <Button size="sm" variant="default" leftSection={<IconExternalLink size={16} />} component={Link} to={fullPage}>{t('wo.openFullPage')}</Button>
          </Group>

          {w.asset ? (
            <Section label={terms.asset}>
              <Text fz="sm" fw={500} truncate="end"><CodeText>{w.asset.assetNumber}</CodeText> · {w.asset.name}</Text>
              {place && <Text fz="xs" c="dimmed" lineClamp={2}>{place}</Text>}
              <Group gap={6} mt={2}><StatusBadge status={w.asset.status} /></Group>
              {w.assetDownSince && (
                <Text fz="xs" fw={600} style={{ color: 'var(--cmx-stopped)' }}>
                  {t('downtime.downSince', { when: fmtDateTime(w.assetDownSince), for: downFor(w.assetDownSince, new Date()) })}
                </Text>
              )}
            </Section>
          ) : place ? (
            <Section label={terms.location}><Text fz="sm" lineClamp={2}>{place}</Text></Section>
          ) : null}

          <Section label={t('wo.assignees')}>
            <Text fz="sm" c={w.assignees.length ? undefined : 'dimmed'} lineClamp={2}>{w.assignees.map((a) => a.fullName).join(', ') || t('wo.noAssignees')}</Text>
          </Section>

          <Section label={t('costCentres.one')}>
            <Text fz="sm" c={w.costCentrePath ? undefined : 'dimmed'} lineClamp={2}>{w.costCentrePath || t('costCentres.noneSet')}</Text>
          </Section>

          {(w.request || w.requestedBy) && (
            <Section label={t('wo.requestedBy')}>
              <Text fz="sm" lineClamp={2}>
                {w.requestedBy ?? w.request?.requesterName}
                {w.request && <>{(w.requestedBy ?? w.request.requesterName) && ' · '}<Anchor component={Link} to={`/work-requests?open=${w.request.id}`} fz="sm">{t('wo.fromRequest', { number: w.request.number })}</Anchor></>}
              </Text>
            </Section>
          )}

          {w.plannedParts.length > 0 && (
            <Section label={t('plan.plannedParts')}>
              <Stack gap={4}>
                {w.plannedParts.map((pp) => (
                  <Group key={pp.id} gap="xs" wrap="nowrap" justify="space-between">
                    <Text fz="sm" truncate="end" style={{ minWidth: 0 }}><CodeText>{pp.partNumber}</CodeText> {pp.partName}</Text>
                    <Text fz="sm" c="dimmed" style={{ flexShrink: 0 }}><CodeText>{fmtQty(pp.quantity)}</CodeText> {pp.unitOfMeasure}</Text>
                  </Group>
                ))}
              </Stack>
            </Section>
          )}
        </Stack>
      )}
    </Box>
  );
}
