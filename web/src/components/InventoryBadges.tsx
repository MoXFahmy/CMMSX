import { useTranslation } from 'react-i18next';
import type { PurchaseOrderStatus, StockTransactionType } from '@/api/types';
import { StatusChip } from './StatusChip';
import { poTone, toneMantine, txTone } from './tones';

const poStatuses: PurchaseOrderStatus[] = ['Draft', 'Submitted', 'Approved', 'PartiallyReceived', 'Received', 'Closed', 'Cancelled'];
export const poStatusColors = Object.fromEntries(poStatuses.map((s) => [s, toneMantine(poTone(s))])) as Record<PurchaseOrderStatus, string>;

export function PoStatusBadge({ status }: { status: PurchaseOrderStatus }) {
  const { t } = useTranslation();
  return <StatusChip tone={poTone(status)} label={t(`poStatus.${status}`)} />;
}

export function TxTypeBadge({ type }: { type: StockTransactionType }) {
  const { t } = useTranslation();
  return <StatusChip tone={txTone(type)} label={t(`txType.${type}`)} />;
}
