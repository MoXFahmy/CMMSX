import { useState } from 'react';
import { Button, Group, Loader, Select, Stack, Switch, Tabs, Text, Tooltip } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useParams, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconSparkles } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import type { FmeaListResponse } from '@/api/types';
import { aiOn, useAiStatus } from '@/components/aiStatus';
import { PageHeader } from '@/components/PageHeader';
import { TranslateButton } from '@/components/TranslateButton';
import { fmtDate, notifyError, notifySuccess } from '@/components/utils';
import { FailureModeEditor } from './FailureModeEditor';
import { ManualsTab } from './ManualsTab';
import { ModesTable } from './ModesTable';
import { ProposalsTab, useProposals, useRefreshProposals } from './ProposalsTab';

type FmeaTab = 'modes' | 'manuals' | 'proposals';
const TABS: FmeaTab[] = ['modes', 'manuals', 'proposals'];
const BANDS = ['high', 'medium', 'low'] as const;

/** A category's FMEA (0.39.0): its failure modes by RPN, its manuals and the AI's proposals. The tab lives in the address. "AI draft" asks the AI for a draft FMEA when AI is on. */
export function FmeaPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { categoryId = '' } = useParams();
  const [params, setParams] = useSearchParams();
  const tab: FmeaTab = TABS.find((x) => x === params.get('tab')) ?? 'modes';
  const canManage = can(P.fmeaManage);
  const [band, setBand] = useState<string | null>(null);
  const [inactive, setInactive] = useState(false);
  // The mode being edited: its id, 'new' for a blank one, or none.
  const [editing, setEditing] = useState<string | null>(null);
  const { data, isLoading, isError } = useQuery({
    queryKey: ['fmea-modes', categoryId, band, inactive],
    queryFn: () => get<FmeaListResponse>('/failure-modes', { categoryId, band, inactive }),
    enabled: !!categoryId,
  });
  const categoryName = data ? data.categoryName : '';
  const { data: ai } = useAiStatus();
  const { data: proposals } = useProposals({ categoryId }, canManage && aiOn(ai));
  const refreshProposals = useRefreshProposals();
  const [drafting, setDrafting] = useState(false);
  // As the server's Used >= Limit: a limit of 0 (AI drafts given no allowance) refuses too.
  const usedUp = !!ai && ai.used >= ai.limit;
  const usedUpText = usedUp && ai ? t('fmea.aiDraftUsedUp', { limit: ai.limit, date: fmtDate(ai.renewsOn) }) : null;
  const draftOpen = !!proposals?.some((p) => p.kind === 'Draft' && (p.status === 'Queued' || p.status === 'Reading'));
  const setTab = (v: string | null) => v && setParams((prev) => { const next = new URLSearchParams(prev); if (v === 'modes') next.delete('tab'); else next.set('tab', v); return next; }, { replace: true });
  const askDraft = async () => {
    setDrafting(true);
    try { await post('/failure-modes/draft', { categoryId }); notifySuccess(t('fmea.aiDraftQueued')); setTab('proposals'); } catch (err) { notifyError(err); } finally { setDrafting(false); await refreshProposals(); }
  };
  return (
    <>
      <PageHeader title={categoryName || t('fmea.title')} subtitle={data?.categoryCode} crumbs={[{ label: t('fmea.title'), to: '/failure-modes' }, { label: categoryName || '…' }]}
        actions={canManage && <Group gap="xs">
          <TranslateButton list="failure-modes" refresh={[['fmea-modes'], ['fmea-mode']]} />
          {aiOn(ai) && (
            <Tooltip label={usedUpText} disabled={!usedUpText} multiline w={260} withArrow>
              <span><Button data-help="fmea.page.ai-draft" variant="light" color="violet" leftSection={<IconSparkles size={16} />} loading={drafting} disabled={draftOpen || usedUp} onClick={() => void askDraft()}>{t('fmea.aiDraft')}</Button></span>
            </Tooltip>
          )}
          {tab === 'modes' && <Button data-help="fmea.page.new-mode" leftSection={<IconPlus size={16} />} onClick={() => setEditing('new')}>{t('fmea.newMode')}</Button>}
        </Group>} />
      <Tabs value={tab} onChange={setTab} keepMounted={false}>
        <Tabs.List data-help="fmea.page.tabs" mb="lg">
          {TABS.map((x) => <Tabs.Tab key={x} value={x}>{t(`fmea.tab.${x}`)}</Tabs.Tab>)}
        </Tabs.List>
        <Tabs.Panel value="modes">
          <Stack gap="md">
            <Group gap="sm" wrap="wrap" align="center">
              <Select aria-label={t('fmea.band.label')} placeholder={t('fmea.band.label')} clearable w={{ base: '100%', xs: 180 }} value={band} onChange={setBand}
                data={BANDS.map((b) => ({ value: b, label: t(`fmea.band.${b}`) }))} />
              <Switch label={t('fmea.showInactive')} checked={inactive} onChange={(e) => setInactive(e.currentTarget.checked)} />
            </Group>
            {isLoading && <Loader size="sm" />}
            {isError && <Text c="red">{t('fmea.loadFailed')}</Text>}
            {data && <ModesTable rows={data.rows} onOpen={setEditing} />}
          </Stack>
        </Tabs.Panel>
        <Tabs.Panel value="manuals"><ManualsTab categoryId={categoryId} /></Tabs.Panel>
        <Tabs.Panel value="proposals"><ProposalsTab categoryId={categoryId} /></Tabs.Panel>
      </Tabs>
      {editing && <FailureModeEditor categoryId={categoryId} categoryCode={data?.categoryCode ?? ''} modeId={editing === 'new' ? null : editing} readOnly={!canManage} onClose={() => setEditing(null)} />}
    </>
  );
}
