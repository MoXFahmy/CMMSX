import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { alertLines } from './AlertBell';

const tEn = i18n.getFixedT('en');
const none = { overdueWorkOrders: null, myOverdueWorkOrders: null, requestsToTriage: null, partsBelowReorder: null };

describe('the bell (0.40.0)', () => {
  it('links permits waiting for me to the list filtered that way', () => {
    const lines = alertLines({ ...none, permitsWaitingForMe: 3 }, tEn);
    const line = lines.find((l) => l.key === 'permits');
    expect(line?.to).toBe('/permits?waiting=me');
    expect(line?.text).toContain('3');
  });
  it('says nothing for none, zero or a person who cannot see permits', () => {
    expect(alertLines({ ...none, permitsWaitingForMe: null }, tEn).some((l) => l.key === 'permits')).toBe(false);
    expect(alertLines({ ...none, permitsWaitingForMe: 0 }, tEn).some((l) => l.key === 'permits')).toBe(false);
    expect(alertLines({ ...none }, tEn).some((l) => l.key === 'permits')).toBe(false);
    expect(alertLines(undefined, tEn)).toEqual([]);
  });
  it('keeps the other lines as they were', () => {
    const keys = alertLines({ ...none, overdueWorkOrders: 2, myOverdueWorkOrders: 1, requestsToTriage: 1, partsBelowReorder: 4, waitingForMyApproval: 1, contractsNeedingAttention: 1, unitsEndingLife: 2 }, tEn).map((l) => l.key);
    expect(keys).toEqual(['overdue', 'triage', 'stock', 'approvals', 'contracts', 'units']);
  });
});
