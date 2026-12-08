import type { Tone } from '@/components/tones';
import { OperatorApiError } from './api';

/** The shapes of the console's client endpoints (ConsoleClientEndpoints.cs). Enums are their names; dates are yyyy-MM-dd; times are ISO. */
export type PlanKind = 'Trial' | 'Paid' | 'Internal';
export type ClientState = 'Active' | 'EndingSoon' | 'ReadOnly' | 'Suspended' | 'DueForDeletion';
export type ClientFilter = 'all' | 'ending' | 'over' | 'readOnly' | 'suspended' | 'trials' | 'setup';

export type ClientRow = {
  id: string; name: string; slug: string; kind: PlanKind; state: ClientState; endsOn: string | null;
  office: number; officeLimit: number | null; technicians: number; technicianLimit: number | null; requesters: number; overLimit: boolean;
  activePeople30: number | null; lastSignInAt: string | null; storageBytes: number | null; workOrders30: number | null;
  aiActionsMonth: number | null; aiCostMonth: number | null; usageDay: string | null;
  /** Being set up: moved from 4CSQL and not yet live (0.29.7). */
  setup: boolean;
};

export type UsageFigures = {
  office: number; technicians: number; requesters: number; activePeople30: number; lastSignInAt: string | null; storageBytes: number;
  workOrders30: number; aiActionsMonth: number; aiCostMonth: number; devices: number;
};
export type ClientAdmin = { id: string; fullName: string; email: string; invited: boolean; lastSignInAt: string | null };
export type HistoryMonth = { month: string; users: number | null; workOrders: number };
export type ExportStatus = 'Queued' | 'Running' | 'Ready' | 'Failed' | 'Expired';
export type ClientExport = { id: string; requestedAt: string; requestedBy: string; status: ExportStatus; size: number | null; readyAt: string | null; expiresAt: string | null; downloadedAt: string | null };
export type LogEntry = { id: string; at: string; operatorName: string; action: string; clientId: string | null; clientName: string | null; changes: unknown; reason: string | null };

/** One CWorks support visit (0.30.1); endedAt and endedHow are null while the operator is still inside. */
export type ClientVisit = { operatorName: string; startedAt: string; endedAt: string | null; endedHow: string | null; reason: string | null };

export type ClientDetail = {
  id: string; name: string; slug: string; kind: PlanKind; state: ClientState; startsOn: string | null; endsOn: string | null; notes: string | null;
  defaultLanguage: string; suspendedManually: boolean; stateChangedAt: string | null; setupSince: string | null; wentLiveAt: string | null; readOnlyUntil: string | null; deletionDueOn: string | null;
  /** A practice copy sends no e-mail, no push and nothing to suppliers (0.45.0). Absent from an older server: false. */
  practice?: boolean;
  officeLimit: number | null; technicianLimit: number | null; usage: UsageFigures; admins: ClientAdmin[]; history: HistoryMonth[]; exports: ClientExport[]; log: LogEntry[]; visits: ClientVisit[];
};

export type DeletionRecord = {
  id: string; clientId: string; clientName: string; slug: string; clientCreatedAt: string; deletedAt: string; deletedBy: string; counts: Record<string, number>;
  exportId: string | null; skippedExportReason: string | null; databaseCopiesGoneBy: string; londonFileVersionsGoneBy: string; filesNotDeleted: number;
  irelandPurgedAt: string | null; irelandPurgedBy: string | null;
  /** The deletion runs in the background (0.29.7): no completedAt until it has removed every record; rowsDeleted of rowsTotal says how far. */
  completedAt: string | null; rowsTotal: number; rowsDeleted: number;
};

export const CLIENTS_KEY = ['operator', 'clients'];
export const clientKey = (id: string) => ['operator', 'client', id];
export const DELETIONS_KEY = ['operator', 'deletions'];
export const OPERATORS_KEY = ['operator', 'operators'];
export const logKey = (clientId?: string) => ['operator', 'log', clientId ?? 'all'];

const LABELS: Record<ClientState, string> = { Active: 'Active', EndingSoon: 'Ending soon', ReadOnly: 'Read-only', Suspended: 'Suspended', DueForDeletion: 'Due for deletion' };
const TONES: Record<ClientState, Tone> = { Active: 'done', EndingSoon: 'caution', ReadOnly: 'warning', Suspended: 'stopped', DueForDeletion: 'stopped' };

export const stateLabel = (s: ClientState): string => LABELS[s] ?? s;
/** The Control Room status tone: Active green, Ending soon yellow, Read-only orange, Suspended and Due for deletion red. */
export const stateTone = (s: ClientState): Tone => TONES[s] ?? 'neutral';
export const stateChip = (s: ClientState) => ({ label: stateLabel(s), tone: stateTone(s) });

export const FILTERS: { value: ClientFilter; label: string }[] = [
  { value: 'all', label: 'All' }, { value: 'ending', label: 'Ending soon' }, { value: 'over', label: 'Over limit' },
  { value: 'readOnly', label: 'Read-only' }, { value: 'suspended', label: 'Suspended' }, { value: 'trials', label: 'Trials' }, { value: 'setup', label: 'Being set up' },
];

export function filterClients(rows: ClientRow[], filter: ClientFilter): ClientRow[] {
  switch (filter) {
    case 'ending': return rows.filter((r) => r.state === 'EndingSoon');
    case 'over': return rows.filter((r) => r.overLimit);
    case 'readOnly': return rows.filter((r) => r.state === 'ReadOnly');
    case 'suspended': return rows.filter((r) => r.state === 'Suspended' || r.state === 'DueForDeletion');
    case 'trials': return rows.filter((r) => r.kind === 'Trial');
    case 'setup': return rows.filter((r) => r.setup);
    default: return rows;
  }
}

/** "4 / 5" with a limit, "4" without one. */
export const seatCell = (used: number, limit: number | null): string => (limit == null ? `${used}` : `${used} / ${limit}`);

const UNITS = ['B', 'KB', 'MB', 'GB', 'TB'];
/** A size in the largest unit that keeps it under 1,024, to one decimal when that matters ("1.5 KB", "5 MB"); "—" for none. */
export function formatBytes(n: number | null | undefined): string {
  if (n == null) return '—';
  let v = n; let u = 0;
  while (v >= 1024 && u < UNITS.length - 1) { v /= 1024; u++; }
  const text = u === 0 ? `${v}` : `${Math.round(v * 10) / 10}`;
  return `${text} ${UNITS[u]}`;
}

export type SortKey = 'name' | 'kind' | 'state' | 'endsOn' | 'office' | 'technicians' | 'requesters' | 'activePeople30' | 'lastSignInAt' | 'storageBytes' | 'workOrders30' | 'aiActionsMonth';

/** How serious each state is, for sorting the State column: Active first, due for deletion last. */
const SEVERITY: Record<ClientState, number> = { Active: 0, EndingSoon: 1, ReadOnly: 2, Suspended: 3, DueForDeletion: 4 };

/** A sorted copy; names without regard to case, figures as numbers, dates as text (they sort as written), states by severity; missing figures last either way. */
export function sortClients(rows: ClientRow[], key: SortKey, dir: 'asc' | 'desc'): ClientRow[] {
  const sign = dir === 'asc' ? 1 : -1;
  const value = (r: ClientRow) => (key === 'state' ? (SEVERITY[r.state] ?? null) : r[key] as string | number | null);
  return [...rows].sort((a, b) => {
    const x = value(a); const y = value(b);
    if (x == null && y == null) return 0;
    if (x == null) return 1;
    if (y == null) return -1;
    const c = typeof x === 'string' && typeof y === 'string' ? x.localeCompare(y, undefined, { sensitivity: 'base' }) : x < y ? -1 : x > y ? 1 : 0;
    return c * sign;
  });
}

/** Reactivating needs a new end date, or "No end", when Ends on is today or earlier (the server refuses otherwise). Dates are yyyy-MM-dd. */
export const needsNewEnd = (endsOn: string | null, today: string): boolean => endsOn != null && endsOn <= today;

/**
 * What saving this plan would do at once when its Ends on is today or earlier (and differs from the saved one), as a question to ask before
 * saving; null when nothing changes that way. Within 14 days of the date the client becomes read-only (nobody is signed out); after that
 * it is suspended and every session ends. A manual suspension holds whatever the dates say, and an internal client is never stopped by them.
 */
export function endsOnWarning(client: Pick<ClientDetail, 'name' | 'endsOn' | 'suspendedManually'>, plan: Pick<PlanValues, 'kind' | 'endsOn'>, today: string): string | null {
  if (!plan.endsOn || plan.endsOn > today || plan.endsOn === (client.endsOn ?? '') || client.suspendedManually || plan.kind === 'Internal') return null;
  const days = Math.round((Date.parse(`${today}T00:00:00Z`) - Date.parse(`${plan.endsOn}T00:00:00Z`)) / 86_400_000);
  return days >= 14
    ? `This suspends ${client.name} now and signs everyone out. Save anyway?`
    : `This makes ${client.name} read-only now: people can view and export, but nothing can be changed. Save anyway?`;
}

/** Whether the export a deletion relies on was downloaded: when, or that it never was and has expired, or until when it can still be. */
export function exportReliance(e: Pick<ClientExport, 'status' | 'downloadedAt' | 'expiresAt'>, now = Date.now()): string {
  if (e.downloadedAt) return `Downloaded on ${fmtDate(e.downloadedAt)}`;
  const gone = e.status === 'Expired' || (e.expiresAt != null && Date.parse(e.expiresAt) <= now);
  return gone ? 'Not downloaded — the file has expired' : `Not downloaded yet, available until ${fmtDate(e.expiresAt)}`;
}

/** The command the AWS administrator runs for a deleted client's Ireland file copies: it takes the client (organization) id, never the deletion record's own id. */
export const purgeCommand = (clientId: string): string => `deploy/aws/dr-purge-org.sh ${clientId}`;

/** A delete that got no proper answer (the load balancer gave up, or the connection dropped): it may still have gone through. */
export const isGatewayTimeout = (e: unknown): boolean => e instanceof OperatorApiError && (e.status === 0 || e.status === 502 || e.status === 503 || e.status === 504);

/** Today as yyyy-MM-dd in the browser's calendar. */
export const todayText = (d = new Date()): string => { return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };

/** The day after `now` as yyyy-MM-dd: the earliest new end date, because today already counts as passed. */
export const tomorrowText = (now = new Date()): string => { const d = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1); return todayText(d); };

/** Copies to the clipboard; false when the browser has none or refuses (an insecure page, a denied permission), so the caller can fall back. */
export async function copyText(text: string): Promise<boolean> {
  try { if (!navigator.clipboard?.writeText) return false; await navigator.clipboard.writeText(text); return true; } catch { return false; }
}

const DATE = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric' });
const DATE_TIME = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });
/** "1 Mar 2026" from yyyy-MM-dd or an ISO time; "—" for none. */
export const fmtDate = (v: string | null | undefined): string => {
  if (!v) return '—';
  const d = /^\d{4}-\d{2}-\d{2}$/.test(v) ? new Date(`${v}T00:00:00`) : new Date(v);
  return Number.isNaN(d.getTime()) ? v : DATE.format(d);
};
export const fmtDateTime = (v: string | null | undefined): string => {
  if (!v) return '—';
  const d = new Date(v);
  return Number.isNaN(d.getTime()) ? v : DATE_TIME.format(d);
};

/** The operator log's action names in words ("ClientSuspended" → "Client suspended"). */
export const actionLabel = (a: string): string => a.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase()).replace(/ ([A-Z])/g, (m) => m.toLowerCase());

/** The plan form's values as typed: empty text or empty number for "none". */
export type PlanValues = { kind: PlanKind; officeUserLimit: number | ''; technicianLimit: number | ''; startsOn: string; endsOn: string; notes: string };

export const emptyPlan = (): PlanValues => ({ kind: 'Paid', officeUserLimit: '', technicianLimit: '', startsOn: '', endsOn: '', notes: '' });
export const planFrom = (c: Pick<ClientDetail, 'kind' | 'officeLimit' | 'technicianLimit' | 'startsOn' | 'endsOn' | 'notes'>): PlanValues => ({
  kind: c.kind, officeUserLimit: c.officeLimit ?? '', technicianLimit: c.technicianLimit ?? '', startsOn: c.startsOn ?? '', endsOn: c.endsOn ?? '', notes: c.notes ?? '',
});

/** The body the plan endpoints take: empty means none. */
export const planBody = (v: PlanValues) => ({
  kind: v.kind, officeUserLimit: v.officeUserLimit === '' ? null : v.officeUserLimit, technicianLimit: v.technicianLimit === '' ? null : v.technicianLimit,
  startsOn: v.startsOn || null, endsOn: v.endsOn || null, notes: v.notes.trim() || null,
});

/** What the server would refuse in a plan (ConsoleClientEndpoints.PlanProblem), so the form says so first; null when fine. */
export function planProblem(v: PlanValues): string | null {
  if (v.officeUserLimit !== '' && v.officeUserLimit < 1) return 'The office users limit is at least 1 (empty for no limit).';
  if (v.technicianLimit !== '' && v.technicianLimit < 0) return "The technicians limit can't be negative (empty for no limit).";
  if (v.startsOn && v.endsOn && v.endsOn < v.startsOn) return "Ends on can't be before Starts on.";
  if (v.kind === 'Trial' && !v.endsOn) return 'A trial needs an end date.';
  if (v.notes.trim().length > 2000) return 'Keep the notes to 2,000 characters.';
  return null;
}
