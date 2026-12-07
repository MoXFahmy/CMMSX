import { useMemo, useState } from 'react';
import { Anchor, Badge, Button, Card, Group, Stack, Text, Title } from '@mantine/core';
import { useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconChevronLeft } from '@tabler/icons-react';
import { fmtZoned } from '@/components/zoned';
import { myToolsWithQueued } from './overlay';
import { ReturnToolModal, type ReturnRow } from './ToolsSection';
import { isOverdue } from './tools';
import { useTech } from './useTech';
import { useOrgZone } from './zone';
import { helpFirst } from '@/help/shell/anchor';

/** My tools (0.41.0): every tool out to me, from the phone's copy with my waiting checkouts and returns on top, so it reads right offline. */
export function MyToolsPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { bundle, queue, sent, userId } = useTech();
  const zone = useOrgZone();
  const [returning, setReturning] = useState<ReturnRow | null>(null);
  const canAct = bundle?.can?.tools ?? false;
  const tools = useMemo(() => myToolsWithQueued(bundle?.myTools ?? [], [...sent, ...queue], bundle?.jobs ?? [], bundle?.userId ?? userId ?? ''), [bundle, sent, queue, userId]);
  const now = new Date();
  return (
    <Stack>
      <Anchor fz="sm" onClick={() => navigate('/tech')}><Group gap={2}><IconChevronLeft size={14} className="mirror-rtl" />{t('tech.myJobs')}</Group></Anchor>
      <Title order={4} data-help="tech.tools.mine">{t('tech.tools.mine')}</Title>
      {/* The list, or the line saying it is empty: after the last tool is returned, the guide points at that line (picture fix 1). */}
      <Stack data-help="tech.tools.list">
        {tools.length === 0 && <Text c="dimmed">{t('tech.tools.noneMine')}</Text>}
        {tools.map((x, n) => (
          <Card key={x.checkoutId} withBorder p="sm"><Group justify="space-between" wrap="nowrap" align="flex-start">
            <div style={{ minWidth: 0 }}>
              <Text fz="sm" fw={600} truncate>{x.unitNumber} · {x.partName}</Text>
              <Text fz="xs" c="dimmed">{x.workOrderNumber ? t('tech.tools.forJob', { job: x.workOrderNumber }) : t('tech.tools.noJob')}</Text>
              <Text fz="xs" c="dimmed">{t('qual.tools.outAt')}: {fmtZoned(x.outAt, zone)}</Text>
              {x.dueBackAt && <Text fz="xs" c="dimmed">{t('qual.tools.dueBack')}: {fmtZoned(x.dueBackAt, zone)}</Text>}
              {(x.overdue || isOverdue(x, now)) && <Badge size="xs" color="red" variant="light">{t('qual.tools.state.overdue')}</Badge>}
            </div>
            {canAct && <Button {...helpFirst(n, 'tech.tools.return')} size="xs" variant="light" onClick={() => setReturning({ checkoutId: x.checkoutId, unitId: x.unitId, unitNumber: x.unitNumber, partName: x.partName, outAt: x.outAt, workOrderId: x.workOrderId })}>{t('qual.tools.return')}</Button>}
          </Group></Card>
        ))}
      </Stack>
      <ReturnToolModal row={returning} onClose={() => setReturning(null)} />
    </Stack>
  );
}
