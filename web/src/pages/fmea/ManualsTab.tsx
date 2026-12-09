import { useState } from 'react';
import { ActionIcon, Anchor, Button, Card, FileButton, Group, Loader, Menu, Stack, Text, Tooltip } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconDots, IconDownload, IconFile, IconSparkles, IconTrash, IconUpload } from '@tabler/icons-react';
import { api, del, get, post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import type { Attachment } from '@/api/types';
import { manualsState, useAiStatus } from '@/components/aiStatus';
import { confirmDelete } from '@/components/confirm';
import { fmtBytes, fmtDate, fromNow, notifyError, notifySuccess } from '@/components/utils';
import { helpFirst } from '@/help/shell/anchor';
import { isWorking } from './fmea';
import { ProposalReview, ProposalRow, useProposals, useRefreshProposals, withReadyIndex } from './ProposalsTab';

const PDF = 'application/pdf';

/**
 * A category's manuals (0.39.0): its PDF attachments, with an upload (PDF only; the server's refusal of anything else, or over 20 MB, is shown as it is) and,
 * per file, "Read with AI" and the readings made of it. The AI reads the whole file once and proposes work templates a person then reviews.
 */
export function ManualsTab({ categoryId }: { categoryId: string }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const qc = useQueryClient();
  const canManage = can(P.fmeaManage);
  const key = ['attachments', 'AssetCategory', categoryId];
  const { data, isLoading, isError } = useQuery({ queryKey: key, queryFn: () => get<Attachment[]>('/attachments', { entityType: 'AssetCategory', entityId: categoryId }) });
  const [busy, setBusy] = useState(false);
  const [reviewing, setReviewing] = useState<string | null>(null);
  const manuals = (data ?? []).filter((a) => a.contentType === PDF);
  // The Review button is drawn only on Ready readings, so the anchor goes to the first manual that has one.
  const { data: allReadings } = useProposals({ categoryId });
  const firstReady = manuals.findIndex((m) => (allReadings ?? []).some((p) => p.attachmentId === m.id && p.status === 'Ready'));
  const upload = async (file: File | null) => {
    if (!file) return;
    setBusy(true);
    try {
      const fd = new FormData();
      fd.set('entityType', 'AssetCategory'); fd.set('entityId', categoryId); fd.append('files', file);
      await api('/attachments', { method: 'POST', body: fd });
      notifySuccess(t('fmea.manuals.uploaded'));
      await qc.invalidateQueries({ queryKey: key });
    } catch (err) { notifyError(err); } finally { setBusy(false); }
  };
  return (
    <Stack gap="md">
      <Group justify="space-between" align="flex-start" wrap="wrap">
        <Text fz="sm" c="dimmed" style={{ flex: '1 1 320px' }}>{t('fmea.manuals.hint')}</Text>
        {canManage && (
          <FileButton accept={PDF} onChange={(f) => void upload(f)}>
            {(props) => <Button {...props} data-help="fmea.manuals.upload" loading={busy} leftSection={<IconUpload size={16} />}>{t('fmea.manuals.upload')}</Button>}
          </FileButton>
        )}
      </Group>
      {isLoading && <Loader size="sm" />}
      {isError && <Text c="red">{t('fmea.loadFailed')}</Text>}
      {data && manuals.length === 0 && <Text c="dimmed">{t('fmea.manuals.none')}</Text>}
      {manuals.map((a, ai) => <ManualCard key={a.id} index={ai} readyFirst={ai === firstReady} file={a} canManage={canManage} onReview={setReviewing} onDeleted={() => qc.invalidateQueries({ queryKey: key })} />)}
      {reviewing && <ProposalReview id={reviewing} onClose={() => setReviewing(null)} />}
    </Stack>
  );
}

/** One manual: its file line, "Read with AI" (hidden when AI or manual readings are off, disabled with the reason when this month's are used up) and its readings. */
function ManualCard({ file, canManage, onReview, onDeleted, index, readyFirst }: { index: number; readyFirst: boolean; file: Attachment; canManage: boolean; onReview: (id: string) => void; onDeleted: () => unknown }) {
  const { t } = useTranslation();
  const { data: status } = useAiStatus();
  const { data: readings } = useProposals({ attachmentId: file.id });
  const refresh = useRefreshProposals();
  const [starting, setStarting] = useState(false);
  const state = canManage ? manualsState(status) : 'hidden';
  const working = isWorking(readings);
  const start = async () => {
    setStarting(true);
    try { await post(`/failure-modes/manuals/${file.id}/read`); notifySuccess(t('fmea.manuals.queued')); } catch (err) { notifyError(err); } finally { setStarting(false); await refresh(); }
  };
  const remove = () => confirmDelete(file.fileName, async () => { try { await del(`/attachments/${file.id}`); await onDeleted(); await refresh(); } catch (e) { notifyError(e); } });
  const usedUp = state === 'usedUp' ? t('fmea.manuals.usedUp', { limit: status?.manuals.limit, date: fmtDate(status?.manuals.renewsOn) }) : null;
  return (
    <Card {...helpFirst(index, 'fmea.manuals.first')} withBorder padding="sm">
      <Stack gap="xs">
        <Group justify="space-between" wrap="nowrap" align="flex-start">
          <Group gap="sm" wrap="nowrap" style={{ minWidth: 0 }}>
            <IconFile size={22} stroke={1.5} />
            <Stack gap={0} style={{ minWidth: 0 }}>
              <Anchor href={`/api/attachments/${file.id}/content`} target="_blank" rel="noopener noreferrer" fz="sm" lineClamp={1}>{file.fileName}</Anchor>
              <Text fz="xs" c="dimmed">{fmtBytes(file.size)} · {file.createdBy ?? ''} · {fromNow(file.createdAt)}</Text>
            </Stack>
          </Group>
          <Group gap="xs" wrap="nowrap">
            {state !== 'hidden' && (
              <Tooltip label={usedUp} disabled={!usedUp} multiline w={260} withArrow>
                <span>
                  <Button size="xs" variant="light" color="violet" leftSection={<IconSparkles size={14} />} loading={starting} disabled={state === 'usedUp' || working} onClick={() => void start()}>{t('fmea.manuals.readWithAi')}</Button>
                </span>
              </Tooltip>
            )}
            <Menu position="bottom-end">
              <Menu.Target><ActionIcon variant="subtle" color="gray" aria-label={t('common.actions')}><IconDots size={16} /></ActionIcon></Menu.Target>
              <Menu.Dropdown>
                <Menu.Item leftSection={<IconDownload size={16} />} component="a" href={`/api/attachments/${file.id}/content?download=true`}>{t('common.download')}</Menu.Item>
                {canManage && <Menu.Item color="red" leftSection={<IconTrash size={16} />} onClick={remove}>{t('common.delete')}</Menu.Item>}
              </Menu.Dropdown>
            </Menu>
          </Group>
        </Group>
        {usedUp && <Text fz="xs" c="orange">{usedUp}</Text>}
        {readings && readings.length > 0 && (
          <Stack gap={6}>
            <Text fz="xs" fw={600} c="dimmed">{t('fmea.manuals.readings')}</Text>
            {withReadyIndex(readings, readyFirst ? 0 : 1)?.map(([r, ri]) => <ProposalRow key={r.id} index={ri} row={r} canManage={canManage} showFile={false} onReview={onReview} />)}
          </Stack>
        )}
      </Stack>
    </Card>
  );
}
