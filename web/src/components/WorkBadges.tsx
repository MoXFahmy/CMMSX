import { useTranslation } from 'react-i18next';
import { IconX } from '@tabler/icons-react';
import type { WorkOrderStatus, WorkPriority, WorkRequestStatus } from '@/api/types';
import { listColorOf } from './listLabels';
import { StatusChip } from './StatusChip';
import { priorityTone, requestTone, toneMantine, woTone } from './tones';

/** Mantine colour names per value (charts and card borders read these; the theme re-tunes the names to the status tones). */
export const woStatusColors: Record<WorkOrderStatus, string> = {
  Open: toneMantine(woTone('Open')), InProgress: toneMantine(woTone('InProgress')), OnHold: toneMantine(woTone('OnHold')),
  Completed: toneMantine(woTone('Completed')), Closed: toneMantine(woTone('Closed')), Cancelled: toneMantine(woTone('Cancelled')),
};
export const priorityColors: Record<WorkPriority, string> = {
  Low: toneMantine(priorityTone('Low')), Medium: toneMantine(priorityTone('Medium')), High: toneMantine(priorityTone('High')), Urgent: toneMantine(priorityTone('Urgent')),
};

export function WoStatusBadge({ status }: { status: WorkOrderStatus }) {
  const { t } = useTranslation();
  return <StatusChip tone={woTone(status)} label={t(`woStatus.${status}`)} muted={status === 'Closed'} icon={status === 'Cancelled' ? IconX : undefined} />;
}

export function PriorityBadge({ value }: { value: WorkPriority }) {
  const { t } = useTranslation();
  const color = listColorOf('priority', value, priorityColors[value]);
  return <StatusChip tone={priorityTone(value)} label={t(`priority.${value}`)} customColor={color !== priorityColors[value] ? color : undefined} />;
}

export function WrStatusBadge({ status }: { status: WorkRequestStatus }) {
  const { t } = useTranslation();
  return <StatusChip tone={requestTone(status)} label={t(`wrStatus.${status}`)} icon={status === 'Cancelled' ? IconX : undefined} />;
}
