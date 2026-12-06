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

describe('the bell, qualifications and tools (0.41.0)', () => {
  it('links qualifications ending to the Expiring qualifications report', () => {
    const line = alertLines({ ...none, qualificationsEnding: 4 }, tEn).find((l) => l.key === 'qualifications');
    expect(line?.to).toBe('/reports/expiring-qualifications');
    expect(line?.text).toContain('4');
  });
  it('links overdue tools to the Tools page filtered to overdue', () => {
    const line = alertLines({ ...none, toolsOverdue: 2 }, tEn).find((l) => l.key === 'tools');
    expect(line?.to).toBe('/inventory/tools?state=overdue');
    expect(line?.text).toContain('2');
  });
  it('says nothing for null or zero', () => {
    for (const key of ['qualifications', 'tools']) {
      expect(alertLines({ ...none, qualificationsEnding: null, toolsOverdue: null }, tEn).some((l) => l.key === key)).toBe(false);
      expect(alertLines({ ...none, qualificationsEnding: 0, toolsOverdue: 0 }, tEn).some((l) => l.key === key)).toBe(false);
      expect(alertLines({ ...none }, tEn).some((l) => l.key === key)).toBe(false);
    }
  });
  it('reads in Arabic', () => {
    const tAr = i18n.getFixedT('ar');
    expect(alertLines({ ...none, toolsOverdue: 1 }, tAr).find((l) => l.key === 'tools')?.text).toContain('متأخرة');
  });
  it('keeps the order of the older lines, then adds these two', () => {
    const keys = alertLines({ ...none, overdueWorkOrders: 2, myOverdueWorkOrders: 1, permitsWaitingForMe: 1, qualificationsEnding: 1, toolsOverdue: 1 }, tEn).map((l) => l.key);
    expect(keys).toEqual(['overdue', 'permits', 'qualifications', 'tools']);
  });
});
