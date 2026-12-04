import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { ReportColumnType } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { fmtDate, fmtDateTime, fmtNumber, fmtPrice } from '@/components/utils';
import { planText, type PlanCell } from './reportCells';

/** How a report's figure is written, by its column type: money in the organization's currency, percent, hours, dates, the PM plan in words. */
export function useReportFmt(): (v: unknown, type: ReportColumnType) => ReactNode {
  const { t } = useTranslation();
  const { me } = useAuth();
  const currency = me?.tenant.settings.currency ?? 'USD';
  return (v, type) => {
    if (v === null || v === undefined || v === '') return '—';
    switch (type) {
      case 'currency': return fmtPrice(Number(v), currency, Math.abs(Number(v)) >= 1000 || Number(v) === 0 ? 0 : 2);
      case 'percent': return `${fmtNumber(Number(v))}%`;
      case 'hours': return fmtNumber(Math.round(Number(v) * 10) / 10);
      case 'number': return fmtNumber(Number(v));
      case 'date': return fmtDate(String(v));
      case 'datetime': return fmtDateTime(String(v));
      case 'plan': return planText(v as PlanCell, t);
      default: return String(v);
    }
  };
}
