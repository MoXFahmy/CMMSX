import { IconAlertCircle, IconAlertTriangleFilled, IconCheck, IconCircle, IconClock, IconMinus, IconPlayerPause, IconPlayerPlayFilled } from '@tabler/icons-react';
import type { AssetStatus, Criticality, PurchaseOrderStatus, StockTransactionType, WorkOrderStatus, WorkPriority, WorkRequestStatus } from '@/api/types';

/** The Control Room status tones (tokens.css `--cmx-<tone>`). The action blue is never a status. */
export type Tone = 'stopped' | 'warning' | 'caution' | 'running' | 'done' | 'waiting' | 'open' | 'neutral';

const wo: Record<WorkOrderStatus, Tone> = { Open: 'open', InProgress: 'running', OnHold: 'waiting', Completed: 'done', Closed: 'done', Cancelled: 'neutral' };
const priority: Record<WorkPriority, Tone> = { Urgent: 'stopped', High: 'warning', Medium: 'neutral', Low: 'neutral' };
const request: Record<WorkRequestStatus, Tone> = { New: 'open', Approved: 'done', Rejected: 'stopped', Cancelled: 'neutral', Closed: 'neutral' };
const asset: Record<AssetStatus, Tone> = { Active: 'running', UnderRepair: 'warning', Inactive: 'neutral', InStorage: 'neutral', Disposed: 'neutral' };
const criticality: Record<Criticality, Tone> = { Critical: 'stopped', High: 'warning', Medium: 'neutral', Low: 'neutral' };
const po: Record<PurchaseOrderStatus, Tone> = { Draft: 'open', Submitted: 'caution', Approved: 'waiting', PartiallyReceived: 'running', Received: 'done', Closed: 'neutral', Cancelled: 'neutral' };
const tx: Record<StockTransactionType, Tone> = { Receipt: 'done', Issue: 'warning', Return: 'running', Adjustment: 'caution', TransferOut: 'waiting', TransferIn: 'waiting', KitOut: 'waiting', KitIn: 'waiting' };

export const woTone = (s: WorkOrderStatus): Tone => wo[s];
export const priorityTone = (p: WorkPriority): Tone => priority[p];
export const requestTone = (s: WorkRequestStatus): Tone => request[s];
export const assetTone = (s: AssetStatus): Tone => asset[s];
export const criticalityTone = (c: Criticality): Tone => criticality[c];
export const poTone = (s: PurchaseOrderStatus): Tone => po[s];
export const txTone = (s: StockTransactionType): Tone => tx[s];

/** The tone's strong colour as a CSS variable. */
export const toneColor = (t: Tone): string => `var(--cmx-${t})`;

/** The Mantine colour name the theme re-tunes to that tone (ruling P10), for charts and `var(--mantine-color-<name>-6)` borders. */
const mantine: Record<Tone, string> = { stopped: 'red', warning: 'orange', caution: 'yellow', running: 'teal', done: 'green', waiting: 'gray', open: 'gray', neutral: 'gray' };
export const toneMantine = (t: Tone): string => mantine[t];

const icons = { stopped: IconAlertTriangleFilled, warning: IconAlertCircle, caution: IconClock, running: IconPlayerPlayFilled, done: IconCheck, waiting: IconPlayerPause, open: IconCircle, neutral: IconMinus };
export const toneIcon = (t: Tone) => icons[t];

/** The tone for a Mantine colour name a helper returns (P10: the helpers keep their colour names; chips map them here). Blue is the action colour, so it reads as "open", not a status. */
const fromMantine: Record<string, Tone> = { red: 'stopped', orange: 'warning', yellow: 'caution', teal: 'running', cyan: 'running', green: 'done', blue: 'open', gray: 'neutral', dark: 'neutral' };
export const toneOfColor = (name: string | null | undefined): Tone => fromMantine[(name ?? '').split('.')[0]] ?? 'neutral';
