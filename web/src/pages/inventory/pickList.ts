/** The store keeper's pick list (0.34.0): the shapes the server sends and the small rules the screen shares. */

export type RequestMark = { requestId: string; requestedBy: string; quantity: number; neededBy: string };
export type PickRow = {
  lineId: string; workOrderId: string; workOrderNumber: string; title: string; partId: string; partNumber: string; partName: string; unit: string; bin?: string | null;
  isKit: boolean; stillToIssue: number; staged: number; available: number; short: number; neededOn?: string | null; late: boolean; requests: RequestMark[];
  stagedAt?: string | null; partsReadyAt?: string | null;
};
export type PutBackRow = {
  lineId: string; workOrderId: string; workOrderNumber: string; partId: string; partNumber: string; partName: string; unitOfMeasure: string; bin?: string | null;
  stagingBin?: string | null; quantity: number; reason: string;
};
export type PickList = { storeId: string; storeCode: string; storeName: string; stagingBin?: string | null; day: string; rows: PickRow[]; putBack: PutBackRow[] };
export type ReadyResult = { workOrderId: string; number: string; some: boolean };

/** The rows grouped by work order, jobs in the order they first appear and each job's rows in the server's bin order. */
export function byJob(rows: PickRow[]): { workOrderNumber: string; rows: PickRow[] }[] {
  const groups = new Map<string, PickRow[]>();
  for (const r of rows) groups.set(r.workOrderNumber, [...(groups.get(r.workOrderNumber) ?? []), r]);
  return [...groups.entries()].map(([workOrderNumber, list]) => ({ workOrderNumber, rows: list }));
}

/** The quantity a row starts with: what is staged already, else what the store can give, never more than is still to issue. */
export const defaultStage = (r: PickRow) => (r.staged > 0 ? r.staged : Math.max(0, Math.min(r.available, r.stillToIssue - r.staged)));

/** The jobs "Mark all staged jobs ready" calls: each once, with something staged and not yet marked ready. */
export function jobsToMark(rows: PickRow[]): string[] {
  const staged = new Set(rows.filter((r) => r.staged > 0).map((r) => r.workOrderId));
  const ready = new Set(rows.filter((r) => r.partsReadyAt).map((r) => r.workOrderId));
  return [...staged].filter((id) => !ready.has(id));
}

/**
 * Where a work order's pick list opens: the store of its first planned line that still has parts to issue, else any planned line's store.
 * Null when no planned line has a store (nothing to pick).
 */
export function pickListLink(workOrderId: string, parts: { storeId?: string | null; quantity: number; issued: number }[]): string | null {
  const withStore = parts.filter((p) => p.storeId);
  const store = (withStore.find((p) => p.quantity - p.issued > 0) ?? withStore[0])?.storeId;
  return store ? `/inventory/pick-lists?workOrder=${workOrderId}&store=${store}` : null;
}
