import { toolLineCost, toolPartChoices } from '@/pages/people/qualifications';

/**
 * Tools on the work order (0.41.0): planned tool cost, which cost lines come from a tool and the bodies the dialogs send. The hours a return starts with
 * (the server's ToolRules.DefaultHours) are in lib/toolHours.ts, shared with the phone.
 */

export type PlannedToolLine = {
  id: string; partId: string; partNumber: string; partName: string; storeId: string | null; storeCode: string | null; quantity: number; plannedHours: number | null;
  rate: number; plannedCost: number; shortage: string | null; notes: string | null;
};
export type ToolOut = { workOrderId: string; checkoutId: string; unitId: string; unitNumber: string; partName: string; employeeName: string | null; outAt: string; dueBackAt: string };
export type ToolBack = {
  checkoutId: string; unitId: string; unitNumber: string; partName: string; employeeName: string | null; outAt: string; returnedAt: string | null; lostAt: string | null;
  hours: number | null; rate: number; charge: number | null; rowVersion: string;
};
export type WorkOrderTools = { planned: PlannedToolLine[]; out: ToolOut[]; returned: ToolBack[] };

/**
 * The stores a planned tool can be taken from: the active stores at the job's site (the server refuses another site's store), plus the line's own store
 * when it is changed, so an older line keeps its store.
 */
export const toolStoreOptions = (stores: { id: string; code: string; name: string; siteId: string; isActive: boolean }[] | undefined, siteId: string, current?: string | null) =>
  (stores ?? []).filter((s) => (s.isActive && s.siteId === siteId) || s.id === current).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }));

/**
 * Whether the work order shows its Tools tab: the server sends no tools (null) while the organization has no tool part and the job has no tool line,
 * so an organization that sets nothing up sees no new tab.
 */
export const showToolsTab = <T extends { tools?: WorkOrderTools | null }>(w: T): w is T & { tools: WorkOrderTools } => !!w.tools;

/** Whether Inventory shows its Tools page button: only once the organization has a tool part (from /auth/me). */
export const showToolsPage = (me: { toolParts?: boolean } | null | undefined): boolean => me?.toolParts === true;

/** Planned hours × quantity × the part's hourly rate, added up (to two places, as the server does). */
export function plannedToolCost(lines: { plannedHours?: number | null; quantity: number; rate: number }[]): number {
  return Math.round(lines.reduce((a, l) => a + (toolLineCost({ quantity: l.quantity, plannedHours: l.plannedHours ?? 0, rate: l.rate }) ?? 0), 0) * 100) / 100;
}

/** A cost line that comes from returning a tool: it can't be edited or deleted from the costs list. */
export const isToolCost = (cost: { toolCheckoutId?: string | null }): boolean => !!cost.toolCheckoutId;

/** The hours box of a return: required (the server reads a blank as no hours and refuses it), so a blank is a field message rather than a rejected save. */
export const hoursRequired = (hours: number | ''): boolean => hours === '';

/** The call that changes the hours of a return: the row's own version goes with it (a change made on a stale row is refused by the server). */
export const changeHoursRequest = (line: { checkoutId: string; rowVersion: string }, hours: number) => ({ url: `/tools/checkouts/${line.checkoutId}`, body: { hours, rowVersion: line.rowVersion } });

/** The most notes the server keeps on a checkout, a return or a planned tool. */
export const MAX_TOOL_NOTES = 300;

/** The options of the planned-tool Select: what the search found, minus tools already planned, with the chosen tool always kept so it still shows after the search text becomes its label. */
export function planToolChoices(parts: { id: string; partNumber: string; name: string }[] | undefined, chosen: { value: string; label: string } | null, taken: string[]): { value: string; label: string }[] {
  const list = toolPartChoices(parts, taken.filter((id) => id !== chosen?.value));
  return chosen && !list.some((c) => c.value === chosen.value) ? [chosen, ...list] : list;
}

// ---------------- Bodies ----------------

/** A checkout from the job: to a person, the job or both; due back left empty is the server's default (end of the day). */
export const checkoutBody = (v: { employeeId: string | null; workOrderId: string | null; dueBackAt: string | null; notes: string }) =>
  ({ employeeId: v.employeeId, workOrderId: v.workOrderId, dueBackAt: v.dueBackAt, notes: v.notes.trim() || null });

export const returnBody = (v: { hours: number | ''; notes: string }, rowVersion?: string) =>
  ({ hours: v.hours === '' ? null : v.hours, notes: v.notes.trim() || null, rowVersion });

/** The tool units in the crib a job's checkout can pick from. */
export type ToolUnitRow = { unitId: string; partId: string; partNumber: string; partName: string; unitNumber: string; serialNumber?: string | null; state: string; storeCode?: string | null };
export const unitOptions = (units: ToolUnitRow[] | undefined, storeCodes?: string[]) =>
  (units ?? []).filter((u) => u.state === 'inCrib' && (!storeCodes || (!!u.storeCode && storeCodes.includes(u.storeCode)))).map((u) => ({ value: u.unitId, label: `${u.partNumber} · ${u.partName} · ${u.unitNumber}${u.storeCode ? ` (${u.storeCode})` : ''}` }));

/** A checkout is for a person, a job or both (the server refuses neither): checked here so the dialog says so on its fields. */
export const hasHolder = (v: { employeeId: string | null; workOrderId: string | null }): boolean => !!v.employeeId || !!v.workOrderId;
