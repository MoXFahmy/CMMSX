import dayjs from 'dayjs';
import type { WorkOrderStatus } from '@/api/types';
import type { PointLimits } from '@/components/measure';
import type { Tone } from '@/components/tones';

/** The job's action bar (0.29.3), fixed above the phone's bottom navigation. */
export const TECH_BAR_HEIGHT = 72;
/** The phone's bottom navigation (My jobs / Scan / Sync); the shell pads every page by it. */
export const TECH_NAV_HEIGHT = 64;
/** Extra room at the foot of the job page so the bar never covers the last step or an input (narrow phones). */
export const jobPageBottom = TECH_BAR_HEIGHT + 16;

/** The bar's main action: start an open or held job, finish one in progress. */
export function primaryJobAction(status: WorkOrderStatus): 'start' | 'pause' | 'finish' | null {
  if (status === 'Open' || status === 'OnHold') return 'start';
  if (status === 'InProgress') return 'finish';
  return null;
}

/** The bar's second action: put an open job on hold; pause one in progress (the same hold flow). */
export function secondaryJobAction(status: WorkOrderStatus): 'hold' | 'pause' | null {
  if (status === 'Open') return 'hold';
  if (status === 'InProgress') return 'pause';
  return null;
}

/** Completing straight from open or on hold stays possible (as before 0.29.3) when Finish isn't the main action. */
export const finishToo = (status: WorkOrderStatus) => status === 'Open' || status === 'OnHold';

/** The due chip's tone: late is stopped (red), otherwise caution (yellow). */
export function dueTone(dueDate: string | null | undefined, dueAt: string | null | undefined, now: Date): Tone {
  const late = dueAt ? dayjs(dueAt).isBefore(now) : dueDate ? dayjs(dueDate).startOf('day').isBefore(dayjs(now).startOf('day')) : false;
  return late ? 'stopped' : 'caution';
}

const set = (x: number | null | undefined): x is number => x !== null && x !== undefined;

/** "24.0–27.6 V": the readings that count as normal (between the alert limits, else the alarm limits); null unless both ends are known. */
export function normalRange(p: PointLimits | undefined): string | null {
  if (!p) return null;
  const low = set(p.alertLow) ? p.alertLow : p.alarmLow;
  const high = set(p.alertHigh) ? p.alertHigh : p.alarmHigh;
  if (!set(low) || !set(high)) return null;
  const d = p.decimals ?? 2;
  return `${low.toFixed(d)}–${high.toFixed(d)}${p.unit ? ` ${p.unit}` : ''}`;
}

/** The strip under the phone's header: no signal, or changes still waiting to be sent. */
export function syncStrip(online: boolean, waiting: number): 'offline' | 'waiting' | null {
  if (!online) return 'offline';
  return waiting > 0 ? 'waiting' : null;
}
