import type { Subscription } from '@/subscription';

/**
 * Whether changes held back stay held after the server's latest word: for a read-only or suspended subscription only a renewal lets them go,
 * and during setup (0.29.7, while CWorks moves the data from 4CSQL) only Go live.
 */
export const stillPaused = (s: Subscription | undefined): boolean => s?.state === 'ReadOnly' || s?.state === 'Suspended' || s?.setup === true;

/** What the phone says about the waiting changes: setup wording during setup, the subscription's otherwise (read-only wins, like the banner). */
export const pausedKey = (s: Subscription | undefined): 'subscription.paused' | 'subscription.setupPaused' =>
  s?.setup && s.state !== 'ReadOnly' ? 'subscription.setupPaused' : 'subscription.paused';
