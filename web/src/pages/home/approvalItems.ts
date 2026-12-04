export type ApprovalsMine = {
  requests: { id: string; number: string; siteName: string; requestedByName?: string | null }[];
  orders: { id: string; number: string; siteName: string; supplierName: string }[];
  stockLevelChanges?: { id: string; number: string; proposedByName: string; lineCount: number }[];
};

export type ApprovalItem = { id: string; kind: 'request' | 'order' | 'stockChange'; to: string; main: string; sub: string };

/** What the home My approvals card lists and counts: requests, orders and (0.38.0) stock level changes waiting for the person. */
export function approvalItems(mine: ApprovalsMine): ApprovalItem[] {
  return [
    ...mine.requests.map((r): ApprovalItem => ({ id: r.id, kind: 'request', to: `/purchasing/requests/${r.id}`, main: r.number, sub: [r.siteName, r.requestedByName].filter(Boolean).join(' · ') })),
    ...mine.orders.map((o): ApprovalItem => ({ id: o.id, kind: 'order', to: `/purchasing/orders/${o.id}`, main: o.number, sub: `${o.supplierName} · ${o.siteName}` })),
    ...(mine.stockLevelChanges ?? []).map((c): ApprovalItem => ({ id: c.id, kind: 'stockChange', to: `/inventory/stock-changes/${c.id}`, main: c.number, sub: c.proposedByName })),
  ];
}
