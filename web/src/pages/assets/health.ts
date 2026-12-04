import type { TFunction } from 'i18next';
import type { ContributorKey, HealthBand, RiskBand } from '@/api/types';

export type { ContributorKey } from '@/api/types';

/** The contributors to an asset's health, in the spec's order. */
export const CONTRIBUTOR_KEYS: ContributorKey[] = ['age', 'pm', 'breakdowns', 'readings', 'backlog', 'downtime', 'cost', 'steps'];

/** Health band colours (Mantine names): good green, fair lime, poor yellow, very poor orange, failing red. No band, grey. */
export function bandTone(band: HealthBand | null | undefined): string {
  switch (band) {
    case 'good': return 'green';
    case 'fair': return 'lime';
    case 'poor': return 'yellow';
    case 'veryPoor': return 'orange';
    case 'failing': return 'red';
    default: return 'gray';
  }
}

/** Risk band colours: low green, medium yellow, high orange, very high red. */
export function riskTone(band: RiskBand | null | undefined): string {
  switch (band) {
    case 'low': return 'green';
    case 'medium': return 'yellow';
    case 'high': return 'orange';
    case 'veryHigh': return 'red';
    default: return 'gray';
  }
}

const num = (v: unknown): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : null);
/** One decimal at most, written with Western digits in both languages. */
const round1 = (v: number) => String(Math.round(v * 10) / 10);

/** Which way breakdowns are going: the last half year against the half year before. */
export function breakdownTrend(last: number, prev: number): 'rising' | 'steady' | 'falling' {
  return last > prev ? 'rising' : last < prev ? 'falling' : 'steady';
}

/** What the calculation saw for one contributor, in words ("4 breakdowns in 12 months, rising"). `t` is the language to write in. */
export function factsText(key: ContributorKey | string, facts: Record<string, unknown> | null | undefined, t: TFunction): string {
  const f = facts ?? {};
  switch (key) {
    case 'age': {
      const age = num(f.effectiveAge), life = num(f.expectedLife);
      if (age === null) return t('healthTab.facts.ageNone');
      return life === null || life <= 0 ? t('healthTab.facts.ageNoLife', { age: round1(age) }) : t('healthTab.facts.age', { age: round1(age), life: round1(life) });
    }
    case 'pm': {
      const counted = num(f.counted) ?? 0, onTime = num(f.onTime) ?? 0, overdue = num(f.overdue) ?? 0;
      return counted === 0 && overdue === 0 ? t('healthTab.facts.pmNone') : t('healthTab.facts.pm', { counted, onTime, overdue });
    }
    case 'breakdowns': {
      const n = num(f.n) ?? 0;
      if (n === 0) return t('healthTab.facts.breakdownsNone');
      return t('healthTab.facts.breakdowns', { count: n, trend: t(`healthTab.trendWord.${breakdownTrend(num(f.last) ?? 0, num(f.prev) ?? 0)}`) });
    }
    case 'readings': {
      const points = num(f.points) ?? 0;
      return points === 0 ? t('healthTab.facts.readingsNone') : t('healthTab.facts.readings', { points, alarms: num(f.alarms) ?? 0, alerts: num(f.alerts) ?? 0 });
    }
    case 'backlog': {
      const open = num(f.open) ?? 0;
      return open === 0 ? t('healthTab.facts.backlogNone') : t('healthTab.facts.backlog', { open, old: num(f.old) ?? 0 });
    }
    case 'downtime': {
      const planned = num(f.planned) ?? 0;
      return planned <= 0 ? t('healthTab.facts.downtimeNone') : t('healthTab.facts.downtime', { down: round1(num(f.down) ?? 0), planned: round1(planned) });
    }
    case 'cost': {
      const ratio = num(f.ratio);
      return ratio === null ? t('healthTab.facts.costNone') : t('healthTab.facts.cost', { percent: Math.round(ratio * 100) });
    }
    case 'steps': {
      const ok = num(f.ok) ?? 0, notOk = num(f.notOk) ?? 0;
      return ok + notOk === 0 ? t('healthTab.facts.stepsNone') : t('healthTab.facts.steps', { notOk, total: ok + notOk });
    }
    default: return '';
  }
}
