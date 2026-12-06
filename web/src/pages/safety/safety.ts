import type { TFunction } from 'i18next';
import type { GasReading, IsolationPointRow, PlanItem, PlanItemInput, SafetySuggestion } from '@/api/types';

/** The lines of a hazard's precautions (one per line), trimmed, blank lines dropped. */
export const precautionLines = (text: string | null | undefined): string[] =>
  (text ?? '').split(/\r?\n/).map((l) => l.trim()).filter((l) => l.length > 0);

/** A limit as the person types it: no trailing zeros ("19.5", "10"). */
const num = (n: number) => String(Number(n.toFixed(3)));

/** A gas reading's limits as one phrase: "19.5–23.5 %vol", "≤ 10 %LEL", "≥ 5 ppm"; empty when it has no limit. */
export function gasLimitLabel(r: GasReading): string {
  const unit = r.unit ? ` ${r.unit}` : '';
  if (r.min !== null && r.max !== null) return `${num(r.min)}–${num(r.max)}${unit}`;
  if (r.max !== null) return `≤ ${num(r.max)}${unit}`;
  if (r.min !== null) return `≥ ${num(r.min)}${unit}`;
  return '';
}

/** The words for an energy type, a lock type or a check method. */
export const enumLabel = (kind: 'energy' | 'lock' | 'verify', value: string, t: TFunction): string => t(`safety.${kind}.${value}`);

/** Rows start unticked: nothing the AI suggests is added until a person ticks it. */
export function startUnticked<T>(rows: T[]): Set<string> {
  void rows;
  return new Set<string>();
}

/** "AI suggested · added by Sara" for an item the AI proposed, "Added by Sara" for the rest; empty when nobody is recorded. */
export function addedByLine(item: Pick<PlanItem, 'fromAi' | 'addedByName'>, t: TFunction): string {
  if (item.fromAi) return item.addedByName ? t('safety.aiAddedBy', { name: item.addedByName }) : t('safety.aiSuggested');
  return item.addedByName ? t('safety.addedBy', { name: item.addedByName }) : '';
}

/** A plan item's own words: "ELEC · Electricity". */
export const planItemLabel = (i: Pick<PlanItem, 'code' | 'name'>): string => `${i.code} · ${i.name}`;

/** The plan's items of one kind, in their order. */
export const planOf = (items: PlanItem[], kind: PlanItem['kind']): PlanItem[] => items.filter((i) => i.kind === kind).sort((a, b) => a.sequence - b.sequence);

/**
 * Codes for new isolation points: "IP-001", "IP-002"… after the highest "IP-nnn" the site already has (inactive points count too, a code is used once per
 * site). The AI proposes a place but no code.
 */
export function nextPointCodes(existing: string[], count: number): string[] {
  const top = existing.reduce((max, c) => Math.max(max, /^IP-(\d+)$/i.exec(c)?.[1] ? Number(/^IP-(\d+)$/i.exec(c)![1]) : 0), 0);
  return Array.from({ length: count }, (_, i) => `IP-${String(top + i + 1).padStart(3, '0')}`);
}

/** The two calls "Add ticked" makes (the app's client in the dialog, a fake in tests). */
export type SuggestClient = {
  get: <T>(path: string, query?: Record<string, string | number | boolean | undefined | null>) => Promise<T>;
  post: <T>(path: string, body?: unknown) => Promise<T>;
};

const samePlace = (a: string, b: string) => a.trim().toLowerCase() === b.trim().toLowerCase();

/**
 * "Add ticked" (0.40.0): the ticked new points are made first (marked as AI suggested), each with the next free code on the site, then every ticked row
 * goes onto the plan through <c>itemsPath</c> in one post, marked as AI suggested. Pressed again after a refusal, it makes no point twice: a point this
 * opening already made (<c>made</c>, by its row in the answer) is used again, and so is an active point already at the same place on the site.
 */
export async function addSuggested(client: SuggestClient, s: SafetySuggestion, ticked: string[], target: { itemsPath: string; siteId?: string | null; assetId?: string | null },
  made: Map<number, string>, needsSite: string): Promise<{ added: number; held: boolean }> {
  const items: PlanItemInput[] = [];
  const fresh: number[] = [];
  for (const id of ticked) {
    const [kind, key] = id.split(':');
    if (kind === 'hazard') items.push({ hazardId: key, fromAi: true });
    else if (kind === 'type') items.push({ permitTypeId: key, fromAi: true });
    else if (kind === 'point') items.push({ isolationPointId: key, fromAi: true });
    else if (kind === 'new') fresh.push(Number(key));
  }
  if (fresh.length > 0) {
    if (!target.siteId) throw new Error(needsSite);
    const existing = await client.get<IsolationPointRow[]>('/isolation-points', { siteId: target.siteId });
    const codes = existing.map((p) => p.code);
    for (const i of fresh) {
      const p = s.newPoints[i];
      let id = made.get(i) ?? existing.find((x) => x.isActive && samePlace(x.where, p.where))?.id;
      if (!id) {
        const [code] = nextPointCodes(codes, 1);
        const point = await client.post<IsolationPointRow>('/isolation-points', {
          siteId: target.siteId, assetId: target.assetId ?? null, locationId: null, code, where: p.where, energyType: p.energyType, lockType: p.lockType, verifyMethod: p.verifyMethod, fromAi: true,
        });
        codes.push(point.code);
        id = point.id;
      }
      made.set(i, id);
      items.push({ isolationPointId: id, fromAi: true });
    }
  }
  const r = await client.post<{ held?: boolean } | null>(target.itemsPath, { items });
  return { added: items.length, held: !!r?.held };
}
