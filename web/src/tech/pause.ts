import type { Subscription } from '@/subscription';

/**
 * Whether changes held back stay held after the server's latest word: for a read-only or suspended subscription only a renewal lets them go,
 * during setup (0.29.7, while CWorks moves the data from 4CSQL) only Go live, and in shadow sync (0.45.0) they stay until the organization leaves it.
 */
export const stillPaused = (s: Subscription | undefined): boolean => s?.state === 'ReadOnly' || s?.state === 'Suspended' || s?.setup === true || s?.shadow === true;

/** What the phone says about the waiting changes: shadow wording in shadow sync, setup wording during setup, the subscription's otherwise (read-only wins, like the banner). */
export const pausedKey = (s: Subscription | undefined): 'subscription.paused' | 'subscription.setupPaused' | 'subscription.shadowPhone' =>
  s?.state === 'ReadOnly' ? 'subscription.paused' : s?.shadow ? 'subscription.shadowPhone' : s?.setup ? 'subscription.setupPaused' : 'subscription.paused';

/**
 * The refusal the phone gives at once, before anything is queued (0.45.0): a shadow organization cannot take work changes, so there is nothing to keep for later.
 * Null otherwise; read-only keeps its own pause and wording.
 */
export const shadowRefusal = (s?: Subscription | null): 'subscription.shadowPhone' | null => (s?.shadow && s.state !== 'ReadOnly' ? 'subscription.shadowPhone' : null);
