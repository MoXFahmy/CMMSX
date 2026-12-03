import { useState } from 'react';
import { Anchor, Badge, Button, Card, Group, List, SimpleGrid, Stack, Text } from '@mantine/core';
import { IconAlertCircle, IconCheck, IconEdit } from '@tabler/icons-react';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { post } from '@/api/client';
import type { TFunction } from 'i18next';
import type { CodeCheck, CodeCheckReason, CodeCheckStatus, CodeRef, WorkOrderDetail } from '@/api/types';
import { CodeSuggestions, useCodeHistory, useCodeSuggestions, type CodeField } from '@/components/CodeSuggestions';
import { LastJobsStrip } from '@/components/LastJobsStrip';
import { StatusChip } from '@/components/StatusChip';
import { fmtDateTime, notifyError, notifySuccess } from '@/components/utils';

/** The list's filter link: every job still to check. */
export const CODES_TO_CHECK = '/work-orders?tab=all&codeCheck=flagged';

const FIELDS: { field: CodeField; label: string; code: (w: WorkOrderDetail) => CodeRef | null | undefined }[] = [
  { field: 'symptomId', label: 'codes.symptom', code: (w) => w.symptom },
  { field: 'failureCodeId', label: 'codes.cause', code: (w) => w.failureCode },
  { field: 'remedyId', label: 'codes.remedy', code: (w) => w.remedy },
];

/**
 * "Codes to check" on a completed or closed work order that is still flagged (0.31.0): why, the codes as recorded, the
 * suggestions (read-only here) and the asset's last jobs, recomputed through the reader's own view. People who may close work
 * confirm the codes or correct them; others only read.
 */
export function CodeCheckPanel(props: PanelProps) {
  const { w } = props;
  const shown = (w.status === 'Completed' || w.status === 'Closed') && w.codeCheck?.status === 'Flagged';
  return shown && w.codeCheck ? <FlaggedPanel {...props} check={w.codeCheck} /> : null;
}

type PanelProps = { w: WorkOrderDetail; canReview: boolean; onCorrect: () => void; onDone: () => Promise<void> };

function FlaggedPanel({ w, check, canReview, onCorrect, onDone }: PanelProps & { check: CodeCheck }) {
  const { t } = useTranslation();
  const { data: history } = useCodeHistory(w.id, true);
  const suggested = useCodeSuggestions(history, { symptomId: w.symptomId ?? null, failureCodeId: w.failureCodeId ?? null, remedyId: w.remedyId ?? null });
  const [confirming, setConfirming] = useState(false);
  const confirm = async () => {
    setConfirming(true);
    try { await post(`/work-orders/${w.id}/code-check/confirm`); notifySuccess(t('codeCheck.confirmed')); await onDone(); }
    catch (e) { notifyError(e); } finally { setConfirming(false); }
  };
  return (
    <Card style={{ borderInlineStart: '3px solid var(--cmx-warning)' }}>
      <Stack gap="sm">
        <Group justify="space-between" gap="xs">
          <Group gap={6}>
            <IconAlertCircle size={18} color="var(--cmx-warning)" aria-hidden />
            <Text component="h3" fw={600} fz="sm">{t('codeCheck.panelTitle')}</Text>
          </Group>
          <Text fz="xs" c="dimmed">{t(`codeCheck.source.${check.source}`)} · {fmtDateTime(check.flaggedAt)}</Text>
        </Group>
        <List size="sm" spacing={2}>
          {check.reasons.map((r) => <List.Item key={r}>{t(`codeCheck.reason.${r}`)}</List.Item>)}
        </List>
        <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="md">
          {FIELDS.map(({ field, label, code }) => {
            const c = code(w);
            return (
              <Stack key={field} gap={4}>
                <Text className="cmx-label">{t(label)}</Text>
                <Text fz="sm" fw={500} c={c ? undefined : 'dimmed'}>{c ? `${c.code} · ${c.name}` : t('codes.notRecorded')}</Text>
                <CodeSuggestions suggestions={suggested[field].suggestions.filter((s) => s.codeId !== c?.id)} names={suggested[field].names} />
              </Stack>
            );
          })}
        </SimpleGrid>
        <LastJobsStrip jobs={history?.lastJobs ?? []} asset={w.asset?.assetNumber} />
        <Group justify="space-between" gap="xs">
          {canReview
            ? <Group gap="xs">
              <Button size="xs" leftSection={<IconCheck size={14} />} loading={confirming} onClick={() => void confirm()}>{t('codeCheck.confirm')}</Button>
              <Button size="xs" variant="default" leftSection={<IconEdit size={14} />} onClick={onCorrect}>{t('codeCheck.correct')}</Button>
            </Group>
            : <span />}
          <Anchor component={Link} to={CODES_TO_CHECK} fz="xs">{t('codeCheck.allToCheck')}</Anchor>
        </Group>
      </Stack>
    </Card>
  );
}

/** The short tags of a check's reasons ("Missing code, Catch-all"), joined in the reader's language. */
function tagList(reasons: CodeCheckReason[], t: TFunction, ar: boolean) {
  return reasons.map((r) => t(`codeCheck.tag.${r}`)).join(ar ? '، ' : ', ');
}

/**
 * The work order list's "Code check" column (0.31.0). Flagged: the status and the reasons as tags. Reviewed (confirmed or
 * corrected): the outcome, with the old reasons shown as past ("Was flagged: …"), never as current problems.
 */
export function CodeCheckCell({ status, reasons }: { status?: CodeCheckStatus | null; reasons?: CodeCheckReason[] | null }) {
  const { t, i18n } = useTranslation();
  if (!status || status === 'Cleared') return <>—</>;
  const tags = reasons ?? [];
  if (status === 'Flagged') {
    return (
      <Group gap={4}>
        <StatusChip tone="warning" label={t('codeCheck.status.Flagged')} />
        {tags.map((r) => <Badge key={r} size="xs" variant="light" color="gray" tt="none">{t(`codeCheck.tag.${r}`)}</Badge>)}
      </Group>
    );
  }
  return (
    <Stack gap={2}>
      <StatusChip tone="done" label={t(`codeCheck.status.${status}`)} />
      {tags.length > 0 && <Text fz="xs" c="dimmed">{t('codeCheck.wasFlagged', { reasons: tagList(tags, t, i18n.language === 'ar') })}</Text>}
    </Stack>
  );
}
