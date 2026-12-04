import type { TFunction } from 'i18next';
import type { ContributorKey, HealthBand, HealthQueueKey, RiskBand } from '@/api/types';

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

/** Largest loss first; equal losses keep the spec's contributor order. Returns a new list. */
export function sortContributors<T extends { key: string; pointsLost: number }>(rows: readonly T[]): T[] {
  const at = (k: string) => CONTRIBUTOR_KEYS.indexOf(k as ContributorKey);
  return [...rows].sort((a, b) => b.pointsLost - a.pointsLost || at(a.key) - at(b.key));
}

/** A points-lost bar's width in percent, against the largest loss. */
export function barPercent(pointsLost: number, most: number): number {
  return most > 0 ? Math.round((pointsLost / most) * 100) : 0;
}

/** The 12-month chart's rows (an unscored day stays a gap, null) and whether there is a line to draw: at least two scored days. */
export function trendPoints(trend: readonly { day: string; health: number | null }[]): { rows: { day: string; health: number | null }[]; hasLine: boolean } {
  const rows = trend.map((p) => ({ day: p.day, health: p.health }));
  return { rows, hasLine: rows.filter((r) => r.health !== null).length >= 2 };
}

/** An optional number field: empty is none (null), a number is itself, and anything else (a half-typed "-") is invalid (undefined), never silently none. */
export function parseOptionalNumber(v: number | string | null | undefined): number | null | undefined {
  if (v === '' || v === null || v === undefined) return null;
  const n = typeof v === 'number' ? v : Number(v);
  return Number.isFinite(n) ? n : undefined;
}

/**
 * The data-quality queues that hold an asset whose contributor has nothing to score (R20). Only the age has a queue: it needs an install date and an expected
 * life, and the facts say which is missing (both, when they say nothing). The other contributors need records of work, which no queue lists.
 */
export function missingQueues(key: ContributorKey | string, facts: Record<string, unknown> | null | undefined): HealthQueueKey[] {
  if (key !== 'age') return [];
  const f = facts ?? {};
  const noDate = num(f.effectiveAge) === null;
  const noLife = (num(f.expectedLife) ?? 0) <= 0;
  const both = noDate === noLife; // facts that say nothing about which is missing (or name neither): list both queues rather than none
  return [...(noDate || both ? ['no-install-date' as const] : []), ...(noLife || both ? ['no-expected-life' as const] : [])];
}

/** The five ratings of the bulk "Assess criticality" dialog, '1' to '5' or null for not rated. */
export type BulkRatings = { safety: string | null; production: string | null; cost: string | null; environment: string | null; likelihood: string | null };

/** An assessment needs the likelihood and at least one consequence axis; with neither, applying would only clear the assets' assessments, which the Health tab's Clear does on purpose. */
export function bulkReady(r: BulkRatings): boolean {
  return r.likelihood !== null && [r.safety, r.production, r.cost, r.environment].some((v) => v !== null);
}

/** The request body for the bulk assessment of the given assets. */
export function bulkBody(ids: readonly string[], r: BulkRatings) {
  const n = (v: string | null) => (v === null ? null : Number(v));
  return { ids: [...ids], safety: n(r.safety), production: n(r.production), cost: n(r.cost), environment: n(r.environment), likelihood: n(r.likelihood) };
}
