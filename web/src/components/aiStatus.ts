import { useQuery } from '@tanstack/react-query';
import { get } from '@/api/client';

/** Whether AI can be used here this month (0.15.0): the server's key, the organization's switch, its limit and use. */
export type AiStatus = {
  configured: boolean; enabled: boolean; ceiling: number; limit: number; used: number; renewsOn: string;
  /** The nameplate readings' own allowance (0.32.0); `available` is what shows the Read nameplate button. */
  readings: { available: boolean; ceiling: number; limit: number; used: number; renewsOn: string };
  /** The manual readings' own allowance (0.39.0), shaped like `readings`. */
  manuals: { available: boolean; ceiling: number; limit: number; used: number; renewsOn: string };
};

/** AI buttons show only when the server has a key and the organization switched AI on. */
export const aiOn = (s?: AiStatus | null) => !!s?.configured && !!s?.enabled;

/**
 * The "Read with AI" button of a manual (0.39.0): hidden when AI is off or the organization's manual limit is 0, shown but disabled when this month's
 * manual readings are used up (the screen says why), otherwise ready.
 */
export function manualsState(s?: AiStatus | null): 'hidden' | 'usedUp' | 'ready' {
  if (!aiOn(s) || !s?.manuals || s.manuals.limit <= 0) return 'hidden';
  return s.manuals.used >= s.manuals.limit || !s.manuals.available ? 'usedUp' : 'ready';
}

export function useAiStatus() {
  return useQuery({ queryKey: ['ai-status'], queryFn: () => get<AiStatus>('/ai/status'), staleTime: 60_000 });
}
