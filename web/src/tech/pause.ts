import type { Subscription } from '@/subscription';

/** Whether changes held back for a read-only subscription stay held after the server's latest word on it: only a renewal (or anything but read-only or suspended) lets them go. */
export const stillPaused = (s: Subscription | undefined): boolean => s?.state === 'ReadOnly' || s?.state === 'Suspended';
