import type { UnitState } from '@/api/types';

/** Serial units (0.24.0): where a unit is, and serial numbers as typed. */
export type { UnitState };

export const UNIT_STATES: UnitState[] = ['InStore', 'Fitted', 'AtRepair', 'Scrapped'];

export const UNIT_STATE_COLOR: Record<UnitState, string> = { InStore: 'teal', Fitted: 'blue', AtRepair: 'orange', Scrapped: 'gray' };

/** Serial numbers from a text box: one per line (commas and semicolons also separate), trimmed, blanks dropped, case and order kept. */
export function parseSerials(text: string): string[] {
  return text.split(/[\r\n,;]+/).map((s) => s.trim()).filter((s) => s.length > 0);
}

/** What's wrong with serials for <needed> pieces: a different count, or the same serial twice (ignoring case, as the server does). */
export function serialProblem(serials: string[], needed: number): 'count' | 'duplicate' | null {
  if (new Set(serials.map((s) => s.toLowerCase())).size !== serials.length) return 'duplicate';
  if (serials.length !== needed) return 'count';
  return null;
}

const HOURS_UNITS = new Set(['h', 'hr', 'hrs', 'hour', 'hours', 'ساعة', 'ساعات']);

/** The meter a fitted unit's running hours follow by default: the asset's first active meter in hours (as the server picks it). */
export function defaultHoursMeter(meters: { id: string; unit: string; isActive: boolean }[]): string | null {
  return meters.find((m) => m.isActive && HOURS_UNITS.has(m.unit.trim().toLowerCase()))?.id ?? null;
}

/** Unit condition (0.34.0): the values the server speaks. */
export type UnitCondition = 'New' | 'Refurbished' | 'Used';
export const UNIT_CONDITIONS: UnitCondition[] = ['New', 'Refurbished', 'Used'];

/** A unit as a picker shows it: "SN 4471 · Refurbished". The caller passes the translated condition, or null when unknown or the setting is off. */
export function unitLabel(serial: string, conditionLabel?: string | null): string {
  return conditionLabel ? `${serial} · ${conditionLabel}` : serial;
}

/** A condition-change note ("New → Used", English enum names from the server) with both names translated; any other note stays as it is. */
export function conditionNote(note: string, label: (condition: UnitCondition) => string): string {
  const m = /^(New|Refurbished|Used) → (New|Refurbished|Used)$/.exec(note);
  return m ? `${label(m[1] as UnitCondition)} → ${label(m[2] as UnitCondition)}` : note;
}
