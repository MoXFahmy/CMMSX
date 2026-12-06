import { ActionIcon, Indicator, Menu, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { IconAlertTriangle, IconBarcode, IconBell, IconCertificate, IconClipboardText, IconFileCertificate, IconPackage, IconShieldLock, IconSignature, IconTool } from '@tabler/icons-react';
import { getBackground } from '@/api/client';

/** Counts the signed-in user may see; null means "not for you". */
export type Alerts = { overdueWorkOrders: number | null; myOverdueWorkOrders: number | null; requestsToTriage: number | null; partsBelowReorder: number | null; waitingForMyApproval?: number | null; contractsNeedingAttention?: number | null;
  /** 0.24.0: serial units reaching the end of their life within 30 days. */
  unitsEndingLife?: number | null;
  /** 0.40.0: permits waiting for this person: Requested ones for approvers, Approved ones for issuers. */
  permitsWaitingForMe?: number | null;
  /** 0.41.0: qualifications that end or ended within 30 days (people.manage), and tools past their due-back time (inventory.view). */
  qualificationsEnding?: number | null; toolsOverdue?: number | null;
  /** 0.30.1: the operators of CWorks support visits open in this organization now. */
  supportVisits?: string[] };

/** The alerts, polled every 2 minutes. One query for the page: the bell and the CWorks support banner share it (no second poll). */
export const useAlerts = () => useQuery({ queryKey: ['alerts'], queryFn: () => getBackground<Alerts>('/alerts'), refetchInterval: 120_000 });

/** The lines of the bell: each count that is more than zero, with the list it opens. Pure, so it can be tested. */
export function alertLines(data: Alerts | undefined, t: TFunction) {
  return [
    data?.overdueWorkOrders ? { key: 'overdue', to: '/work-orders?view=overdue', icon: IconAlertTriangle, color: 'red',
      text: t('alerts.overdue', { count: data.overdueWorkOrders, mine: data.myOverdueWorkOrders ?? 0 }) } : null,
    data?.requestsToTriage ? { key: 'triage', to: '/work-requests?tab=New', icon: IconClipboardText, color: 'blue', text: t('alerts.triage', { count: data.requestsToTriage }) } : null,
    data?.partsBelowReorder ? { key: 'stock', to: '/inventory?low=true', icon: IconPackage, color: 'orange', text: t('alerts.lowStock', { count: data.partsBelowReorder }) } : null,
    data?.waitingForMyApproval ? { key: 'approvals', to: '/approvals', icon: IconSignature, color: 'teal', text: t('alerts.approvals', { count: data.waitingForMyApproval }) } : null,
    data?.contractsNeedingAttention ? { key: 'contracts', to: '/contracts?attention=true', icon: IconFileCertificate, color: 'indigo',
      text: t('alerts.contracts', { count: data.contractsNeedingAttention }) } : null,
    data?.unitsEndingLife ? { key: 'units', to: '/inventory/units?ending=30', icon: IconBarcode, color: 'grape', text: t('alerts.unitsEnding', { count: data.unitsEndingLife }) } : null,
    data?.permitsWaitingForMe ? { key: 'permits', to: '/permits?waiting=me', icon: IconShieldLock, color: 'violet', text: t('alerts.permits', { count: data.permitsWaitingForMe }) } : null,
    data?.qualificationsEnding ? { key: 'qualifications', to: '/reports/expiring-qualifications', icon: IconCertificate, color: 'yellow',
      text: t('alerts.qualificationsEnding', { count: data.qualificationsEnding }) } : null,
    data?.toolsOverdue ? { key: 'tools', to: '/inventory/tools?state=overdue', icon: IconTool, color: 'red', text: t('alerts.toolsOverdue', { count: data.toolsOverdue }) } : null,
  ].filter((x) => x !== null);
}

/** Header bell: what needs attention now, each line opening the filtered list. */
export function AlertBell() {
  const { t } = useTranslation();
  const { data } = useAlerts();
  const lines = alertLines(data, t);
  const total = (data?.overdueWorkOrders ?? 0) + (data?.requestsToTriage ?? 0) + (data?.partsBelowReorder ?? 0) + (data?.waitingForMyApproval ?? 0) + (data?.contractsNeedingAttention ?? 0)
    + (data?.unitsEndingLife ?? 0) + (data?.permitsWaitingForMe ?? 0) + (data?.qualificationsEnding ?? 0) + (data?.toolsOverdue ?? 0);
  return (
    <Menu position="bottom-end" width={300}>
      <Menu.Target>
        <Indicator label={total > 99 ? '99+' : total} size={16} color="red" disabled={total === 0} offset={4}>
          <ActionIcon variant="subtle" color="gray" size="lg" aria-label={t('alerts.title')}><IconBell size={18} /></ActionIcon>
        </Indicator>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>{t('alerts.title')}</Menu.Label>
        {lines.length === 0 && <Text fz="sm" c="dimmed" px="sm" py={6}>{t('alerts.none')}</Text>}
        {lines.map((l) => (
          <Menu.Item key={l.key} component={Link} to={l.to} leftSection={<l.icon size={16} color={`var(--mantine-color-${l.color}-6)`} />}>{l.text}</Menu.Item>
        ))}
      </Menu.Dropdown>
    </Menu>
  );
}
